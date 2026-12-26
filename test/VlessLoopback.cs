using System;
using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
// These tests never enable TUN, touch the Windows trust store, or contact a public server.
// Both sides of the TLS connection use an ephemeral certificate in memory only.
static partial class Tests {
    static D TestCertificate(){
        Core.Verify(Core.Xray);
        var info=new ProcessStartInfo(Core.Xray,"tls cert -domain=localhost -expire=1h -json"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            WorkingDirectory=Environment.SystemDirectory
        };
        using(var proc=Process.Start(info)){
            Task<string> json=proc.StandardOutput.ReadToEndAsync();
            proc.BeginErrorReadLine();
            if(!proc.WaitForExit(6000)){proc.Kill();throw new TimeoutException("Test certificate");}
            Check(proc.ExitCode==0,"Failed to create a temporary certificate");
            var result=Codec.Read<D>(json.Result);
            Check(result.ContainsKey("certificate")&&result.ContainsKey("key"),"Missing certificate");
            return result;
        }
    }
    static string ServerSide(Server server,D cert,D outbound) {
        var stream=Codec.Read<D>(Codec.Write(outbound["streamSettings"]));
        stream["tlsSettings"]=new {certificates=new[]{cert}};
        var inbound=new {listen="127.0.0.1",port=server.Port,protocol="vless",
            settings=new {clients=new[]{new {id=server.Id}},decryption="none"},streamSettings=stream};
        return Codec.Write(new {log=new {loglevel="none"},inbounds=new[]{inbound},
            routing=new {rules=new[]{new {type="field",ip=new[]{"127.0.0.1/32"},outboundTag="local"}}},
            outbounds=new object[]{new {protocol="blackhole",tag="deny"},new {protocol="blackhole",tag="local",settings=new {response=new {type="http"}}}}});
    }
    static void TrustTestCertificate(D outbound,D cert){
        D tls=(D)((D)outbound["streamSettings"])["tlsSettings"];
        tls["disableSystemRoot"]=true;
        tls["certificates"]=new[]{new {usage="verify",certificate=cert["certificate"]}};
    }
    // The test server has no network egress. Its local blackhole returns a known HTTP 403
    // only after it has accepted the TLS session and decoded a loopback VLESS destination.
    static void RelayResponse(int proxy,bool socks){
        using(var client=new TcpClient()){
            client.Connect(IPAddress.Loopback,proxy);
            using(var stream=client.GetStream()){
                stream.ReadTimeout=5000;stream.WriteTimeout=5000;
                if(socks)Socks(stream,9090,null);
                string target=(socks?"":"http://127.0.0.1:9090")+"/j0vp";
                Send(stream,Encoding.ASCII.GetBytes("GET "+target+" HTTP/1.1\r\nHost: 127.0.0.1:9090\r\nConnection: close\r\n\r\n"));
                using(var reader=new StreamReader(stream,Encoding.ASCII)){
                    string status=reader.ReadLine();
                    Check(status!=null && status.StartsWith("HTTP/1.") && status.Contains(" 403 "),"Expected relay test response, got "+status);
                }
            }
        }
    }
    static void VlessRoundTrip(string transport,bool bridge,int policy=0,bool match=false){
        var cert=TestCertificate();
        int relayPort=Port();
        string url="vless://"+Guid.NewGuid().ToString()+"@127.0.0.1:"+relayPort+
            "?security=tls&sni=localhost&type="+transport+"&host=localhost&path=%2Fj0vp&serviceName=j0vp";
        var profile=new Server(url);
        var outbound=profile.Outbound(profile.Host);
        using(var relay=new Core())using(var client=new Core())using(var bridgeCore=new Core()){
            relay.Start(Core.Xray,ServerSide(profile,cert,outbound));
            relay.WaitPort(relayPort);
            TrustTestCertificate(outbound,cert);
            int local=Port();
            client.Start(Core.Xray,Plans.Xray(outbound,local,bridge?Password:null));
            client.WaitPort(local);
            int entry=local;
            if(bridge){
                // Exercise the same sing-box SOCKS outbound without creating a virtual network adapter.
                entry=Port();
                string path=Process.GetCurrentProcess().MainModule.FileName;
                var plan=Codec.Read<D>(Plans.Tunnel(local,"192.0.2.20",0,policy,new[]{match?path:path+".other.exe"},Password));
                plan["inbounds"]=new[]{new {type="mixed",listen="127.0.0.1",listen_port=entry}};
                ((D)plan["route"])["auto_detect_interface"]=false;
                bridgeCore.Start(Core.Box,Codec.Write(plan));
                bridgeCore.WaitPort(entry);
            }
            if(policy==0){
                RelayResponse(entry,false);
                RelayResponse(entry,true);
            }else{
                bool viaRelay=policy==1?match:!match;
                Exchange(entry,false,null,viaRelay);
                Exchange(entry,true,null,viaRelay);
            }
        }
    }
    static void VlessScenarios(){
        foreach(string t in new[]{"tcp","ws","grpc","httpupgrade","xhttp"}){
            string current=t;
            Test("VLESS + TLS over "+t+" (HTTP and SOCKS5, loopback)",delegate{VlessRoundTrip(current,false);});
        }
        Test("sing-box authenticated bridge to VLESS + TLS (loopback)",delegate{VlessRoundTrip("tcp",true);});
        Test("Per-app include list, selected process uses relay",delegate{VlessRoundTrip("tcp",true,1,true);});
        Test("Per-app include list, unselected process connects directly",delegate{VlessRoundTrip("tcp",true,1,false);});
        Test("Per-app exclude list, selected process connects directly",delegate{VlessRoundTrip("tcp",true,2,true);});
        Test("Per-app exclude list, unselected process uses relay",delegate{VlessRoundTrip("tcp",true,2,false);});
    }
}
}


