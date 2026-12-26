using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using D = System.Collections.Generic.Dictionary<string, object>;

namespace J0Vpn {
static partial class Tests {
    const string Prefix="vless://12121212-1212-4212-8212-121212121212@node.example.org:443?";
    const string Link=Prefix+"security=tls&type=ws&path=%2Fa%3Fx%3D1&host=edge.example.org#%D0%A2%D0%B5%D1%81%D1%82";
    const string Password="synthetic-local-test-password";
    const string App=@"C:\Program Files (x86)\Тест\[#1] + x\Game.Exe";
    static int failures;
    static void Check(bool ok,string detail) { if(!ok) throw new Exception(detail); }
    static void Test(string name, Action run) {
        try { run(); Console.WriteLine("PASS  "+name); }
        catch(Exception ex){ failures++;Console.WriteLine("FAIL  "+name+"  "+ex); }
    }
    static void Reject(Action run) {
        try { run(); } catch(Notice){return;}
        throw new Exception("Invalid input accepted");
    }
    static void Import() {
        int n;
        var raw="\ufeff"+Link+"\r\n"+Link+"\nvmess://invalid\nvless://bad\n"+Prefix+"type=raw&security=tls#Second";
        foreach(string value in new[]{raw,Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+','-').Replace('/','_')}){
            var servers=Server.Parse(value,out n);
            Check(servers.Count==2 && n==2,"Skipping and deduplication: "+servers.Count+" ok / "+n+" skipped");
            var s=servers.First();
            Check(s.Name=="Тест" && s.Host=="node.example.org" && s.Port==443 && s.Transport=="ws","Decoded server fields");
            Check(servers[1].Transport=="tcp","raw alias");
            Check(!s.ToString().Contains(s.Id),"Authentication in display label");
            string outbound=Codec.Write(s.Outbound("192.0.2.1"));
            Check(outbound.Contains("/a?x=1") && outbound.Contains("edge.example.org") && outbound.Contains("node.example.org"),"WS host, SNI and path");
        }
        foreach(string invalid in new[]{Prefix+"security=none",Prefix+"security=tls&allowInsecure=true",Prefix+"security=tls&pinSHA256=abc",Prefix+"security=tls&security=none",Prefix+"security=tls&host=example.org%0A", Prefix+"security=tls&allowInsecure=1",Prefix+"security=reality",Prefix+"security=tls&type=bad", "not-a-link",new string('x',2000001)})
            Reject(delegate{int skipped;Server.Parse(invalid,out skipped);});
        Reject(delegate{Plans.Tunnel(10555,"192.0.2.1",1,1,new string[0]);});
    }
    static void Dpapi() {
        string old=Store.Folder;
        Store.Folder=AppDomain.CurrentDomain.BaseDirectory;
        string key="dpapi-"+Guid.NewGuid().ToString("N");
        string file=Store.FileOf(key);
        try{
            var p=new Preferences{Links=new[]{Link},Apps=new List<string>{App},Family=3,Mode=3,Dns=2,Mtu=1280};
            Store.Save(key,p);p.English=true;Store.Save(key,p);
            byte[] data=File.ReadAllBytes(file);
            Check(!Encoding.UTF8.GetString(data).Contains("vless://"),"Secret stored in clear text");
            var copy=Store.Load<Preferences>(key);
            Check(copy.English && copy.Links.Single()==Link && copy.Apps.Single()==App,"DPAPI round trip");
            Check(copy.Family==3 && copy.Mode==3 && copy.Dns==2 && copy.Mtu==1280,"Persisted DNS, MTU, mode and IP family");
            var legacy=Codec.Read<Preferences>("{\"Version\":1}");
            Check(legacy.Family==0 && legacy.Dns==0 && legacy.Mtu==1400,"Legacy profile defaults");
            data[data.Length-1]^=1;File.WriteAllBytes(file,data);
            try {Store.Load<Preferences>(key);}
            catch(System.Security.Cryptography.CryptographicException){return;}
            throw new Exception("Accepted modified DPAPI record");
        }finally{if(File.Exists(file)) File.Delete(file);Store.Folder=old;}
    }
    static void Validate(string path,string json) {
        Core.Verify(path);
        var info=new ProcessStartInfo(path,path==Core.Xray?"run -test -format json -c stdin:":"check -c stdin"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true
        };
        using(var p=Process.Start(info)){
            Task<string> e=p.StandardError.ReadToEndAsync(),o=p.StandardOutput.ReadToEndAsync();
            var bytes=Encoding.UTF8.GetBytes(json);
            p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
            p.StandardInput.Close();
            if(!p.WaitForExit(6000)){p.Kill();throw new TimeoutException();}
            Check(p.ExitCode==0,e.Result+o.Result);
        }
    }
    static void Xray() {
        Core.Verify(Core.Xray);
        foreach(string query in new[]{"type=tcp&security=tls","type=ws&security=tls&path=%2Fa","type=grpc&security=tls&serviceName=test","type=httpupgrade&security=tls","type=xhttp&security=tls&mode=auto","type=tcp&security=reality&flow=xtls-rprx-vision&sni=edge.example.org&sid=1234&fp=chrome&pbk=AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA"}){
            var s=new Server(Prefix+query);
            var cfg=Plans.Xray(s.Outbound("192.0.2.1"),10999);
            Check(cfg.Contains("\"listen\":\"127.0.0.1\""),"Non-local listener");
            Validate(Core.Xray,cfg);
        }
    }
    static void Box(){
        Core.Verify(Core.Box);
        for(int stack=0;stack<3;stack++)for(int policy=0;policy<4;policy++){
            string addr=stack==1?"2001:db8::1":"192.0.2.5";
            string cfg=Plans.Tunnel(10999,addr,stack,policy,new[]{App},Password);
            Check(cfg.Contains("hijack-dns") && cfg.Contains("cloudflare-dns.com") && cfg.Contains("\"detour\":\"vpn\""),"Tunnel DNS");
            var plan=Codec.Read<D>(cfg);
            var route=(D)plan["route"];
            Check(Rows(plan,"outbounds").Cast<D>().Any(x=>(string)x["type"]=="direct") == (policy==1 || policy==2),"Direct routing availability");
            var rules=Rows(route,"rules").Cast<D>().ToList();
            Check((string)rules.First()["action"]=="hijack-dns" &&
                ((string)rules.Last()["action"]=="reject")== (policy==3),"Strict policy ordering");
            Check((string)route["final"]==(policy==1?"direct":"vpn"),"Default route");
            if(policy!=0){
                var rule=(D)((System.Collections.IList)route["rules"]).Cast<D>().Single(r=>r.ContainsKey("process_path_regex"));
                Check((string)rule["outbound"]==(policy==2?"direct":"vpn"),"Application route");
                string pattern=(string)((System.Collections.IList)rule["process_path_regex"])[0];
                Check(Regex.IsMatch(App.ToUpperInvariant(),pattern) && !Regex.IsMatch(App+".other",pattern) && !Regex.IsMatch(@"D:\Game.Exe",pattern),"Path bounds and escaping");
            }
            Check(cfg.Contains(addr+(stack==1?"/128":"/32")),"Server route exclusion");
            Validate(Core.Box,cfg);
        }
    }
    static byte[] Receive(Stream s,int count){
        var bytes=new byte[count];
        for(int at=0;at<count;){int n=s.Read(bytes,at,count-at);if(n==0)throw new EndOfStreamException();at+=n;}
        return bytes;
    }
    static void Send(Stream s,params byte[] bytes){s.Write(bytes,0,bytes.Length);}
    static void Socks(Stream s,int port,string password) {
        Send(s,5,1,(byte)(password==null?0:2));
        byte[] response=Receive(s,2);
        Check(response[0]==5 && response[1]==(password==null?0:2),"SOCKS negotiation");
        if(password!=null){
            Send(s,1,4); Send(s,Encoding.ASCII.GetBytes("j0vp"));Send(s,(byte)password.Length);Send(s,Encoding.ASCII.GetBytes(password));
            Check(Receive(s,2)[1]==0,"Password rejected");
        }
        Send(s,5,1,0,1,127,0,0,1,(byte)(port>>8),(byte)port);
        var h=Receive(s,4);
        Check(h[0]==5 && h[1]==0,"SOCKS dial");
        Receive(s,(h[3]==1?4:h[3]==4?16:s.ReadByte())+2);
    }
    static void Exchange(int proxy,bool socks,string password,bool viaRelay=false) {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        try{
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var serve=viaRelay?Task.FromResult(0):(Task)Task.Run(delegate{
                using(var accepted=listener.AcceptTcpClient())using(var stream=accepted.GetStream()){
                    stream.ReadTimeout=4000;
                    var text=new StreamReader(stream,Encoding.ASCII);
                    Check(text.ReadLine().StartsWith("GET /j0vp "),"Unexpected request");
                    for(int i=0;i<64;i++){
                        string header=text.ReadLine();
                        if(String.IsNullOrEmpty(header))break;
                        Check(!header.StartsWith("Proxy-Authorization:",StringComparison.OrdinalIgnoreCase),"Proxy forwarded credentials to origin");
                    }
                    Send(stream,Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\nJ0VP-OK"));
                }
            });
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,proxy);
                using(var stream=client.GetStream()){
                    stream.ReadTimeout=5000;stream.WriteTimeout=5000;
                    if(socks)Socks(stream,port,password);
                    string host="127.0.0.1:"+port;
                    string auth=(!socks && password!=null)?BasicHeader("j0vp",password):"";
                    Send(stream,Encoding.ASCII.GetBytes("GET "+(socks?"":"http://"+host)+"/j0vp HTTP/1.1\r\nHost: "+host+"\r\n"+auth+"Connection: close\r\n\r\n"));
                    using(var reader=new StreamReader(stream,Encoding.ASCII)){
                        string line=reader.ReadLine();
                        if(viaRelay){
                            Check(line!=null && line.Contains(" 403 ") && !listener.Pending(),"Expected VLESS relay");
                            return;
                        }
                        Check(line!=null && line.Contains(" 200 "),"Expected direct HTTP success. Received "+line);
                        for(int i=0;i<64 && !String.IsNullOrEmpty(reader.ReadLine());i++){}
                        var body=new char[7]; Check(reader.ReadBlock(body,0,7)==7 && new string(body)=="J0VP-OK","HTTP response");
                    }
                }
            }
            Check(serve.Wait(3000),"Responder did not finish");
        }finally{listener.Stop();}
    }
    static int Port(){
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try{return ((IPEndPoint)listener.LocalEndpoint).Port;}finally{listener.Stop();}
    }
    static void Loop(bool socks){
        int port=Port();
        using(var core=new Core()){
            core.Start(Core.Xray,Plans.Xray(new {protocol="freedom"},port));
            core.WaitPort(port); Exchange(port,socks,null);
        }
        Check(!System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x=>x.Port==port && IPAddress.Loopback.Equals(x.Address)),"Listener survived disposal");
    }
    static void Auth(){
        int port=Port();
        using(var core=new Core()){
            core.Start(Core.Xray,Plans.Xray(new {protocol="freedom"},port,Password));
            core.WaitPort(port);
            Exchange(port,true,Password);
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,port);
                using(var stream=client.GetStream()){
                    stream.ReadTimeout=3000;
                    Send(stream,5,1,0);
                    var reply=Receive(stream,2);
                    Check(reply[0]==5 && reply[1]==255,"Unauthenticated SOCKS accepted");
                }
            }
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,port);
                using(var stream=client.GetStream()){
                    stream.ReadTimeout=3000;
                    int target=Port(); Send(stream,Encoding.ASCII.GetBytes("GET http://127.0.0.1:"+target+"/authcheck HTTP/1.1\r\nHost: 127.0.0.1:"+target+"\r\nConnection: close\r\n\r\n"));
                    using(var reader=new StreamReader(stream,Encoding.ASCII)){
                        var result=reader.ReadLine();
                        Check(result==null || result.Contains("407") || result.Contains("403"),"Unauthenticated HTTP response "+result);
                    }
                }
            }
        }
    }
    static void Targets(){
        foreach(string value in new[]{"127.0.0.1","0.0.0.0","10.9.9.9","172.16.0.1","100.65.0.5","169.254.169.254","192.168.1.1","224.0.0.1","::1","fc00::1","fe80::1","::ffff:127.0.0.1","2001:db8::1"}){
            Check(!NetworkTarget.IsPublic(IPAddress.Parse(value)),"Reserved address "+value);
        }
        foreach(string value in new[]{"1.1.1.1","2606:4700:4700::1111"})
            Check(NetworkTarget.IsPublic(IPAddress.Parse(value)),"Public address "+value);
        // Numeric literals only, no DNS lookup or connection attempt.
        const string v4="1.1.1.1",v6="2606:4700:4700::1111";
        foreach(int family in new[]{0,1,2})Check(NetworkTarget.Resolve(v4,family).Equals(IPAddress.Parse(v4)),"IPv4 family");
        foreach(int family in new[]{0,1,3})Check(NetworkTarget.Resolve(v6,family).Equals(IPAddress.Parse(v6)),"IPv6 family");
        Reject(delegate{NetworkTarget.Resolve(v4,3);});
        Reject(delegate{NetworkTarget.Resolve(v6,2);});
        Reject(delegate{NetworkTarget.Resolve(v4,-1);});
        Reject(delegate{NetworkTarget.Resolve(v4,4);});
        foreach(string value in new[]{"http://127.0.0.1/","https://127.0.0.1/","file:///C:/test","https://user:test@127.0.0.1/"})
            Reject(delegate{Subscription.Get(value);});
    }
    public static int Main(){
        Test("IP family selection and reserved address exclusions",Targets); Test("Import and validation",Import);
        Test("DPAPI round trip, overwrite and tamper rejection",Dpapi);
        Test("Xray config validation for 5 transports and REALITY",Xray);
        Test("sing-box validation for 3 stacks x 4 policies",Box);
        Test("HTTP proxy, loopback only",delegate{Loop(false);});
        Test("SOCKS5 proxy, loopback only",delegate{Loop(true);});
        Test("Private SOCKS5 authentication and anonymous access rejection",Auth);
        Test("VLESS REALITY Vision (localhost TLS, HTTP and SOCKS5)",RealityRoundTrip);
        RouteFailureScenarios();
        FragmentScenarios();
        VlessScenarios();
        OptionsScenarios();
        ProtocolScenarios();
        CatalogScenarios();
        return failures==0?0:1;
    }
}
}
