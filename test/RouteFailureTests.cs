using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
static partial class Tests {
    enum Expected { Relay, Refused, BadLogin }

    // The destination is a passive listener, never accepted by the test. Even a
    // short-lived attempt to reach it directly stays queued and fails the test.
    // The relay cannot dial it either: only a local blackhole returns the HTTP 403.
    static void CheckRoute(int proxy,TcpListener trap,string password,Expected expected){
        int port=((IPEndPoint)trap.LocalEndpoint).Port;
        foreach(bool socks in new[]{false,true}){
            try{
                using(var client=new TcpClient()){
                    client.Connect(IPAddress.Loopback,proxy);
                    using(var s=client.GetStream()){
                        s.ReadTimeout=9000;s.WriteTimeout=3000;
                        if(socks){
                            Send(s,5,1,(byte)(password==null?0:2));
                            var choice=Receive(s,2);
                            Check(choice[0]==5 && choice[1]==(password==null?0:2),"SOCKS negotiation failed");
                            if(password!=null){
                                Send(s,1,4);Send(s,Encoding.ASCII.GetBytes("j0vp"));
                                Send(s,(byte)password.Length);Send(s,Encoding.ASCII.GetBytes(password));
                                var auth=Receive(s,2);
                                Check(auth[0]==1 && (auth[1]!=0)==(expected==Expected.BadLogin),"SOCKS authentication decision");
                                if(expected==Expected.BadLogin)continue;
                            }
                        }
                        try{
                            if(socks){
                                Send(s,5,1,0,1,127,0,0,1,(byte)(port>>8),(byte)port);
                                var reply=Receive(s,4);
                                Check(reply[0]==5,"Unexpected SOCKS version");
                                if(reply[1]!=0){
                                    Check(expected==Expected.Refused && reply[1]<=8,"Unexpected SOCKS refusal");
                                    continue;
                                }
                                Receive(s,(reply[3]==1?4:reply[3]==4?16:s.ReadByte())+2);
                            }
                            string host="127.0.0.1:"+port;
                            string authHeader=!socks && password!=null?BasicHeader("j0vp",password):"";
                            string request="GET "+(socks?"":"http://"+host)+"/test HTTP/1.1\r\nHost: "+host+
                                "\r\n"+authHeader+"Connection: close\r\n\r\n";
                            Send(s,Encoding.ASCII.GetBytes(request));
                            string line=new StreamReader(s,Encoding.ASCII).ReadLine();
                            if(expected==Expected.Refused && line==null)continue;
                            Check(line!=null && line.StartsWith("HTTP/1."),"Missing HTTP response");
                            string status=line.Split(' ')[1];
                            if(expected==Expected.Relay)Check(status=="403","Did not reach the relay");
                            if(expected==Expected.BadLogin)Check(status=="407","Expected an authentication challenge");
                            if(expected==Expected.Refused)Check(new[]{"500","502","503","504"}.Contains(status),
                                "Unusable upstream returned unexpected status "+status);
                        }catch(IOException e){
                            // A connection can close immediately or after a SOCKS success
                            // reply. Do not mistake a timeout or a broken test for refusal.
                            if(expected!=Expected.Refused)throw;
                            var cause=e.InnerException as SocketException;
                            if(!(e is EndOfStreamException) && (cause==null ||
                                (cause.SocketErrorCode!=SocketError.ConnectionReset && cause.SocketErrorCode!=SocketError.ConnectionAborted)))throw;
                        }
                    }
                }
            }finally{Check(!trap.Pending(),"Direct connection detected through "+(socks?"SOCKS5":"HTTP"));}
        }
    }

    static void LocalAuthFailure(){
        var trap=new TcpListener(IPAddress.Loopback,0);trap.Start();
        try{
            int proxy=Port();
            using(var core=new Core()){
                core.Start(Core.Xray,Plans.Xray(new {protocol="freedom"},proxy,Password,false));
                core.WaitPort(proxy);
                Exchange(proxy,true,Password);
                Exchange(proxy,false,Password);
                CheckRoute(proxy,trap,Password+"-wrong",Expected.BadLogin);
                Check(core.Alive,"Local proxy stopped on rejected password");
            }
        }finally{trap.Stop();}
    }

    static int StartProxy(Core client,int relayPort,D trusted,string secret,bool bridge){
        string uri="trojan://"+Uri.EscapeDataString(secret)+"@127.0.0.1:"+relayPort+"?security=tls&sni=localhost";
        var profile=new Server(uri);
        var outbound=Codec.Read<D>(Codec.Write(profile.Outbound("127.0.0.1")));
        TrustTestCertificate(outbound,trusted);
        int port=Port();
        string cfg=Plans.Xray(outbound,port,Password,bridge);
        D plan=Codec.Read<D>(cfg);
        Check((string)Rows(plan,"outbounds").Cast<D>().Single()["protocol"]=="trojan","Unexpected fallback outbound");
        var inbound=Rows(plan,"inbounds").Cast<D>().Single();
        Check((bool)((D)inbound["settings"])["udp"]==bridge,"Incorrect local UDP setting");
        client.Start(Core.Xray,cfg);client.WaitPort(port);
        return port;
    }

    static int StartMixedBridge(Core bridge,int upstream,int policy,bool match){
        int proxy=Port();
        string exe=Process.GetCurrentProcess().MainModule.FileName;
        var cfg=Codec.Read<D>(Plans.Tunnel(upstream,"127.0.0.1",0,policy,new[]{match?exe:exe+".other.exe"},Password));
        cfg["inbounds"]=new[]{new {type="mixed",listen="127.0.0.1",listen_port=proxy}};
        ((D)cfg["route"])["auto_detect_interface"]=false;
        bridge.Start(Core.Box,Codec.Write(cfg));bridge.WaitPort(proxy);
        return proxy;
    }

    enum Condition { WrongSecret, BadCertificate, RelayStops, BridgeStops, Selected, Unselected }
    static void UpstreamFailure(Condition condition){
        var trap=new TcpListener(IPAddress.Loopback,0);trap.Start();
        try{
            var cert=TestCertificate();
            int port=Port(),target=((IPEndPoint)trap.LocalEndpoint).Port;
            using(var relay=new Core())using(var client=new Core())using(var bridge=new Core()){
                relay.Start(Core.Xray,RelayConfig("trojan","tcp",RelaySecret,port,cert,target));
                relay.WaitPort(port);
                bool useBridge=condition==Condition.BridgeStops || condition==Condition.Selected || condition==Condition.Unselected;
                int proxy=StartProxy(client,port,cert,RelaySecret,useBridge);
                CheckRoute(proxy,trap,Password,Expected.Relay);
                if(useBridge){
                    int policy=condition==Condition.BridgeStops?1:3;
                    int mixed=StartMixedBridge(bridge,proxy,policy,condition!=Condition.Unselected);
                    if(condition==Condition.Unselected){
                        CheckRoute(mixed,trap,null,Expected.Refused);
                        CheckRoute(proxy,trap,Password,Expected.Relay);
                    }else{
                        CheckRoute(mixed,trap,null,Expected.Relay);
                        client.Dispose();
                        CheckRoute(mixed,trap,null,Expected.Refused);
                    }
                    Check(bridge.Alive,"Bridge stopped unexpectedly");
                }else if(condition==Condition.RelayStops){
                    relay.Dispose();
                    CheckRoute(proxy,trap,Password,Expected.Refused);
                    Check(client.Alive,"Local proxy stopped with the relay");
                }else{
                    using(var denied=new Core()){
                        int blocked=StartProxy(denied,port,condition==Condition.BadCertificate?TestCertificate():cert,
                            condition==Condition.WrongSecret?RelaySecret+"-wrong":RelaySecret,false);
                        CheckRoute(blocked,trap,Password,Expected.Refused);
                        Check(denied.Alive,"Proxy stopped on remote rejection");
                    }
                    CheckRoute(proxy,trap,Password,Expected.Relay);
                }
            }
            Check(!trap.Pending(),"Late direct connection detected");
        }finally{trap.Stop();}
    }

    static void PreserveRoutes(){
        string other=@"C:\Another\Demo.App.exe";
        foreach(int policy in new[]{1,2,3}){
            var p=new Preferences{Policy=policy,Dns=1,Lookup=2,Mtu=1280,Stack=2,Apps=new List<string>{App,other}};
            string profile="trojan://demo@127.0.0.1:443?sni=localhost#Demo";
            // Catalog operations only. The reserved example domain is never contacted.
            string sub="https://subscription.example.org/synthetic";
            int skipped;
            var servers=Catalog.Import(p,new List<Server>(),Server.Parse(profile,out skipped),sub,false);
            Catalog.Import(p,servers,Server.Parse(profile.Replace("demo@","updated@"),out skipped),sub,true);
            p=Codec.Read<Preferences>(Codec.Write(p));
            var profiles=Catalog.Restore(p,out skipped);
            Check(skipped==0 && profiles.Single().Id=="updated" && p.Policy==policy && p.Lookup==2 &&
                p.Dns==1 && p.Mtu==1280 && p.Stack==2,"Subscription changed saved settings");
            string cfg=Plans.Tunnel(p.Port,"127.0.0.1",p.Stack,p.Policy,p.Apps,Password,p.Dns,p.Mtu);
            D plan=Codec.Read<D>(cfg);
            var resolver=Rows((D)plan["dns"],"servers").Cast<D>().Single();
            Check((string)resolver["detour"]=="vpn" && (string)((D)resolver["tls"])["server_name"]=="dns.quad9.net","Saved DoH selection lost");
            var rules=Rows((D)plan["route"],"rules").Cast<D>().ToList();
            Check((string)rules[0]["action"]=="hijack-dns","DNS priority lost");
            var apps=rules.Single(r=>r.ContainsKey("process_path_regex"));
            string[] patterns=Rows(apps,"process_path_regex").Cast<string>().ToArray();
            Check((string)apps["outbound"]==(policy==2?"direct":"vpn") && patterns.Length==2 &&
                patterns.Any(x=>Regex.IsMatch(App,x)) && patterns.Any(x=>Regex.IsMatch(other,x)) &&
                !patterns.Any(x=>Regex.IsMatch(other+".exe",x)),"Saved application selection lost");
            Validate(Core.Box,cfg);
        }
    }
    static void RouteFailureScenarios(){
        Test("Protected HTTP and SOCKS5 reject a wrong local password",LocalAuthFailure);
        Test("No direct fallback after remote password rejection",delegate{UpstreamFailure(Condition.WrongSecret);});
        Test("No direct fallback after TLS trust failure",delegate{UpstreamFailure(Condition.BadCertificate);});
        Test("No direct fallback when the relay stops",delegate{UpstreamFailure(Condition.RelayStops);});
        Test("Include list: no direct fallback when Xray stops",delegate{UpstreamFailure(Condition.BridgeStops);});
        Test("Strict list: selected process reaches relay and stops with Xray",delegate{UpstreamFailure(Condition.Selected);});
        Test("Strict list: unselected process blocked with a healthy relay",delegate{UpstreamFailure(Condition.Unselected);});
        Test("Subscription refresh preserves encrypted DNS and application rules",PreserveRoutes);
    }
}
}
