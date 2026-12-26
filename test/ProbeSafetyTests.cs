using System;
using System.IO;
using System.ComponentModel;
using System.Threading;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace J0Vpn {
// The proxy has exactly one outbound: a loopback-only SOCKS test peer. That peer
// terminates TLS itself. No host lookup, external connections or trust-store changes.
// Exit codes: 0 all checks passed, 1 failure, 2 TLS test skipped due to missing Schannel credentials.
static class ProbeSafetyTests {
    static void Check(bool yes,string message){if(!yes)throw new Exception(message);}
    static int FreePort(){
        var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        try{return ((IPEndPoint)server.LocalEndpoint).Port;}finally{server.Stop();}
    }
    static byte[] Read(Stream stream,int count){
        var b=new byte[count];
        for(int i=0;i<count;){
            int n=stream.Read(b,i,count-i);
            if(n<=0)throw new EndOfStreamException();
            i+=n;
        }
        return b;
    }
    static void Write(Stream stream,params byte[] b){stream.Write(b,0,b.Length);}
    static void AcceptTarget(Stream stream,Uri expected){
        byte[] greeting=Read(stream,2);
        Check(greeting[0]==5 && Read(stream,greeting[1]).Contains((byte)0),"SOCKS negotiation");
        Write(stream,5,0);
        byte[] request=Read(stream,4);
        Check(request.SequenceEqual(new byte[]{5,1,0,3}),"Expected SOCKS domain request without DNS");
        string hostname=Encoding.ASCII.GetString(Read(stream,Read(stream,1)[0]));
        var port=Read(stream,2);
        Check(hostname==expected.IdnHost && port[0]*256+port[1]==expected.Port,"Unexpected CONNECT authority");
        Write(stream,5,0,0,1,127,0,0,1,0,0);
    }
    static void Relay(TcpListener front,int port,Uri destination,string password){
        string basic=Convert.ToBase64String(Encoding.ASCII.GetBytes("j0vp:"+password));
        for(int attempt=0;attempt<4;attempt++){
            using(var downstream=front.AcceptTcpClient())using(var client=downstream.GetStream())
            using(var upstream=new TcpClient()){
                client.ReadTimeout=6000;client.WriteTimeout=6000;
                var header=new StringBuilder();
                while(header.Length<16384){
                    int b=client.ReadByte();Check(b>=0,"Proxy request ended before headers");
                    header.Append((char)b);
                    int n=header.Length;
                    if(n>=4 && header[n-4]=='\r' && header[n-3]=='\n' && header[n-2]=='\r' && header[n-1]=='\n')break;
                }
                var lines=header.ToString().Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
                Check(lines[0].StartsWith("CONNECT "+destination.IdnHost+":443 HTTP/1."),"Expected HTTP CONNECT");
                bool auth=lines.Any(line=>line.Equals("Proxy-Authorization: Basic "+basic,StringComparison.Ordinal));
                upstream.Connect(IPAddress.Loopback,port);
                using(var proxy=upstream.GetStream()){
                    Write(proxy,Encoding.ASCII.GetBytes(header.ToString()));
                    if(!auth){
                        // Xray sends a 407 and closes, then HttpWebRequest retries with credentials.
                        proxy.ReadTimeout=4000;
                        proxy.CopyTo(client);
                        continue;
                    }
                    proxy.ReadTimeout=4000;
                    using(var reader=new StreamReader(proxy,Encoding.ASCII)){
                        string response=reader.ReadLine();
                        Check(response!=null && response.Contains(" 200 "),"Xray rejected CONNECT");
                    }
                    // End this transport-only test before TLS. The application cannot
                    // mistake this phase for a successful health check.
                    Write(client,Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    return;
                }
            }
        }
        throw new Exception("CONNECT with Basic credentials was never sent");
    }
    static void Serve(TcpListener server,Uri expected,X509Certificate2 certificate,string password){
        using(var client=server.AcceptTcpClient())using(var wire=client.GetStream()){
            wire.ReadTimeout=6000;wire.WriteTimeout=6000;
            AcceptTarget(wire,expected);
            if(certificate==null){Respond(wire,expected,password);return;}
            using(var tls=new SslStream(wire)){
                tls.AuthenticateAsServer(certificate,false,SslProtocols.Tls12,false);
                Respond(tls,expected,password);
            }
        }
    }
    static void Respond(Stream tls,Uri expected,string password){
        var reader=new StreamReader(tls,Encoding.ASCII,false,1024,true);
        Check(reader.ReadLine()=="HEAD "+expected.PathAndQuery+" HTTP/1.1","Incorrect origin request line");
        bool host=false,complete=false;
        string basic=Convert.ToBase64String(Encoding.ASCII.GetBytes("j0vp:"+password));
        for(int i=0;i<64;i++){
            string header=reader.ReadLine();
            Check(header!=null,"Truncated origin headers");
            if(header==""){complete=true;break;}
            string name=header.Split(':')[0].Trim();
            Check(!name.Equals("Proxy-Authorization",StringComparison.OrdinalIgnoreCase) &&
                  !name.Equals("Authorization",StringComparison.OrdinalIgnoreCase) &&
                  !header.Contains(password) && !header.Contains(basic),"Credentials leaked to the origin");
            if(header.Equals("Host: "+expected.IdnHost,StringComparison.OrdinalIgnoreCase))host=true;
        }
        Check(complete && host,"Incomplete origin request or invalid host header");
        Write(tls,Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"));
    }
    static HttpWebRequest Build(int port,string password){
        var request=ConnectionProbe.Build(port,password);
        var uri=request.RequestUri;
        Check(uri.Scheme=="https" && !request.Proxy.IsBypassed(uri) &&
              request.Proxy.GetProxy(uri)==new Uri("http://127.0.0.1:"+port+"/"),"Expected explicit loopback proxy");
        return request;
    }
    static bool Run(X509Certificate2 certificate){
        string password=Guid.NewGuid().ToString("N");
        var peer=new TcpListener(IPAddress.Loopback,0);
        peer.Start();
        try{
            int proxy=FreePort(),target=((IPEndPoint)peer.LocalEndpoint).Port;
            using(var core=new Core()){
                var local=new {protocol="socks",settings=new {servers=new[]{new {address="127.0.0.1",port=target}}}};
                core.Start(Core.Xray,Plans.Xray(local,proxy,password,false));
                core.WaitPort(proxy);
                var bad=Build(proxy,password+"-bad");
                Check(ConnectionProbe.Run(bad)<0 && !peer.Pending(),"Proxy accepted an incorrect password");
                Console.WriteLine("PASS  Wrong proxy password refused");
                // Separately inspect the HTTP request generated with the same proxy, including
                // on hosts where the Windows TLS provider cannot acquire client credentials.
                var plain=(HttpWebRequest)WebRequest.Create("http://synthetic.invalid/");
                plain.Proxy=Build(proxy,password).Proxy;plain.Method="HEAD";plain.KeepAlive=false;
                plain.AllowAutoRedirect=false;plain.Timeout=6000;
                Check(!plain.Proxy.IsBypassed(plain.RequestUri),"No direct requests allowed");
                var checkHeaders=Task.Run(()=>Serve(peer,plain.RequestUri,null,password));
                long ok=ConnectionProbe.Run(plain);
                Check(checkHeaders.Wait(4000) && ok>=0,"Local HTTP HEAD failed");
                Console.WriteLine("PASS  HTTP HEAD with the same proxy, no credentials at synthetic origin");
                var front=new TcpListener(IPAddress.Loopback,0);
                front.Start();
                try{
                    var connect=Build(((IPEndPoint)front.LocalEndpoint).Port,password);
                    var dest=connect.RequestUri;
                    var relay=Task.Run(()=>Relay(front,proxy,dest,password));
                    var localPeer=Task.Run(()=>{
                        using(var sock=peer.AcceptTcpClient())using(var wire=sock.GetStream()){
                            wire.ReadTimeout=4000;
                            AcceptTarget(wire,dest);
                            Check(wire.ReadByte()==-1,"Unexpected plaintext after CONNECT");
                        }
                    });
                    Check(ConnectionProbe.Run(connect)<0,"A closed tunnel must not report success");
                    Check(relay.Wait(3000) && localPeer.Wait(3000),"No local CONNECT through the proxy");
                    Console.WriteLine("PASS  HTTP CONNECT with Basic credentials via Xray into local SOCKS peer");
                }finally{front.Stop();}
                var req=Build(proxy,password);
                var strict=req.ServerCertificateValidationCallback;
                Check(strict!=null && !strict(req,certificate,null,SslPolicyErrors.RemoteCertificateChainErrors),
                    "The production request must reject an untrusted certificate");
                // Pin this generated test certificate only on this individual test request.
                byte[] pin=certificate.RawData;
                req.ServerCertificateValidationCallback=(s,c,chain,e)=>c!=null && c.GetRawCertData().SequenceEqual(pin);
                var targetUri=req.RequestUri;
                var serve=Task.Run(()=>Serve(peer,targetUri,certificate,password));
                bool credentialsUnavailable=false;
                try{
                    using(var result=(HttpWebResponse)req.GetResponse())
                        Check(result.StatusCode==HttpStatusCode.NoContent,"Missing synthetic response");
                }catch(WebException e){
                    if(serve.IsFaulted)throw serve.Exception.GetBaseException();
                    var win=e.GetBaseException() as Win32Exception;
                    if(win==null || win.NativeErrorCode!=unchecked((int)0x8009030E))throw;
                    credentialsUnavailable=true;
                }
                if(credentialsUnavailable){
                    try{Check(serve.Wait(3000),"No local SOCKS destination");}
                    catch(AggregateException e){if(!(e.GetBaseException() is IOException))throw;}
                    Console.WriteLine("SKIP  Schannel SEC_E_NO_CREDENTIALS before TLS handshake. HTTPS HEAD not verified.");
                    return false;
                }
                Check(serve.Wait(3000),"No local SOCKS connection from Xray");
                Console.WriteLine("PASS  Password-protected CONNECT + TLS HEAD, no proxy credentials at origin");
                return true;
            }
        }finally{peer.Stop();}
    }
    public static int Main(){
        try{
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            using(var deadline=new Timer(_=>{Console.Error.WriteLine("Local probe test timeout");Environment.Exit(1);},null,45000,Timeout.Infinite))
            using(var key=new RSACng(2048)){
                var builder=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                // Schannel needs a key container for the loopback server, disposed with this certificate.
                using(var generated=builder.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1))){
                    string pass=Guid.NewGuid().ToString("N");
                    byte[] blob=generated.Export(X509ContentType.Pfx,pass);
                    try{
                        using(var cert=new X509Certificate2(blob,pass,X509KeyStorageFlags.UserKeySet))return Run(cert)?0:2;
                    }finally{Array.Clear(blob,0,blob.Length);}
                }
            }
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
}
