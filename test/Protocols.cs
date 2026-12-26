using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Linq;
using System.Text;
using System.Threading;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
// All credentials are synthetic. Endpoints in profile examples are never dialed.
// Live relay tests use only 127.0.0.1 and generate their own TLS trust in memory.
static partial class Tests {
    const string RelaySecret="local-@test:+only";
    static string Base64Url(string value){
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+','-').Replace('/','_');
    }
    static string SIP002(string method,string secret,string target){
        return "ss://"+Base64Url(method+":"+secret)+"@"+target;
    }
    static string TestKey(int bytes){
        return Convert.ToBase64String(Enumerable.Range(1,bytes).Select(i=>(byte)(255-i)).ToArray());
    }
    static void CheckProfile(string link,string protocol,string secret){
        var s=new Server(link);
        Check(s.Protocol==protocol && s.Host=="node.example.org" && s.Port==443,"Incorrect profile endpoint or protocol for "+protocol);
        Check(!s.ToString().Contains(secret) && !s.ToString().Contains(Uri.EscapeDataString(secret)),"Profile label contains a credential");
        var outbound=Codec.Read<D>(Codec.Write(s.Outbound("192.0.2.5")));
        string wire=protocol=="hysteria2"?"hysteria":protocol;
        Check((string)outbound["protocol"]==wire,"Incorrect Xray protocol");
        var settings=(D)outbound["settings"];
        if(settings.ContainsKey("servers"))settings=Rows(settings,"servers").Cast<D>().Single();
        Check((string)settings["address"]=="192.0.2.5" && (int)settings["port"]==443,"Configured destination mismatch");
        if(protocol!="hysteria2")Check((string)settings["password"]==secret,"Password encoding changed");
        if(protocol!="shadowsocks"){
            var stream=(D)outbound["streamSettings"];
            var tls=(D)stream["tlsSettings"];
            Check((string)stream["security"]=="tls" && (string)tls["serverName"]=="edge.example.org","Incorrect TLS server name");
            Check(!tls.ContainsKey("allowInsecure") || !(bool)tls["allowInsecure"],"Disabled TLS verification");
            if(protocol=="hysteria2"){
                var hy=(D)stream["hysteriaSettings"];
                Check((string)stream["network"]=="hysteria" && (int)hy["version"]==2 && (string)hy["auth"]==secret,"Hysteria2 authentication");
            }
        }
        Validate(Core.Xray,Plans.Xray(outbound,10999,Password));
    }
    static void ImportProtocols(){
        string trojan="trojan://"+Uri.EscapeDataString(RelaySecret)+"@node.example.org:443?sni=edge.example.org#Trojan";
        string ss=SIP002("aes-256-gcm",RelaySecret,"node.example.org:443")+"#SS";
        string hy2="hy2://user:pass@node.example.org?sni=edge.example.org&insecure=0#QUIC";
        string raw=String.Join("\n",new[]{Link,trojan,ss,hy2,ss,"trojan://bad","ss://bad","hy2://bad","unknown://none"});
        foreach(string value in new[]{raw,Base64Url("\ufeff"+raw)}){
            int skipped;
            var servers=Server.Parse(value,out skipped);
            Check(skipped==4 && servers.Count==4,"Mixed subscription count or deduplication");
            Check(servers.Select(s=>s.Protocol).SequenceEqual(new[]{"vless","trojan","shadowsocks","hysteria2"}),"Mixed subscription order");
            Check(servers.Select(s=>s.Name).SequenceEqual(new[]{"Тест","Trojan","SS","QUIC"}),"Subscription labels");
        }
    }
    static void TrojanProfiles(){
        foreach(string transport in new[]{"tcp","ws","grpc","httpupgrade","xhttp"}){
            string url="trojan://"+Uri.EscapeDataString(RelaySecret)+"@node.example.org:443?security=tls&sni=edge.example.org&type="+transport;
            CheckProfile(url,"trojan",RelaySecret);
        }
        CheckProfile("trojan://secret@node.example.org:443?sni=edge.example.org","trojan","secret");
    }
    static void ShadowsocksProfiles(){
        string target="node.example.org:443";
        foreach(string cipher in new[]{"aes-128-gcm","aes-256-gcm","chacha20-ietf-poly1305","xchacha20-ietf-poly1305"}){
            CheckProfile(SIP002(cipher,RelaySecret,target),"shadowsocks",RelaySecret);
            CheckProfile("ss://"+cipher+":"+Uri.EscapeDataString(RelaySecret)+"@"+target,"shadowsocks",RelaySecret);
        }
        CheckProfile("ss://2022-blake3-chacha20-poly1305:"+Uri.EscapeDataString(TestKey(32))+"@"+target,"shadowsocks",TestKey(32));
        foreach(int size in new[]{16,32}){
            string method="2022-blake3-aes-"+(size*8)+"-gcm",key=TestKey(size);
            CheckProfile("ss://"+method+":"+Uri.EscapeDataString(key)+"@"+target,"shadowsocks",key);
        }
    }
    static void HysteriaProfiles(){
        CheckProfile("hy2://user:pass@node.example.org?sni=edge.example.org&insecure=0","hysteria2","user:pass");
        CheckProfile("hysteria2://"+Uri.EscapeDataString(RelaySecret)+"@node.example.org:443/?sni=edge.example.org","hysteria2",RelaySecret);
    }
    static void InvalidProfiles(){
        string trojan="trojan://test@node.example.org:443?",hy2="hy2://test@node.example.org:443?";
        string ss="@node.example.org:443";
        string[] invalid={
            trojan+"security=none",trojan+"allowInsecure=1",trojan+"type=unsupported",trojan+"sni=host%0D",
            "trojan://@node.example.org:443","trojan://bad%0Apass@node.example.org:443",
            "ss://aes-128-cfb:bad"+ss,"ss://none:bad"+ss,"ss://aes-128-gcm:"+ss,"ss://not-base64!"+ss,
            "ss://"+Base64Url("aes-256-gcm:secret")+ss+"?plugin=unsupported",
            "ss://2022-blake3-aes-256-gcm:"+Uri.EscapeDataString(TestKey(16))+ss,
            "ss://2022-blake3-aes-128-gcm:invalid"+ss,
            hy2+"insecure=1",hy2+"obfs=salamander&obfs-password=test",hy2+"sni=first&sni=second",
            "hysteria2://@node.example.org","hy2://pass@node.example.org:65536"
        };
        for(int i=0;i<invalid.Length;i++){
            try{int skipped;Server.Parse(invalid[i],out skipped);}
            catch(Notice){continue;}
            throw new Exception("Invalid protocol profile #"+(i+1)+" accepted");
        }
    }
    static int UdpPort(){
        using(var endpoint=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            return ((IPEndPoint)endpoint.Client.LocalEndPoint).Port;
    }
    static void AwaitUdp(Core relay,int port){
        for(int i=0;i<80 && relay.Alive;i++){
            if(IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(ep=>ep.Address.Equals(IPAddress.Loopback) && ep.Port==port))return;
            Thread.Sleep(50);
        }
        throw new Exception("Loopback UDP listener not ready");
    }
    static string RelayConfig(string type,string method,string secret,int port,D cert,int targetPort=9090){
        D inbound=new D{{"listen","127.0.0.1"},{"port",port},{"protocol",type}};
        if(type=="shadowsocks"){
            inbound["settings"]=new {method=method,password=secret,network="tcp"};
        }else if(type=="trojan"){
            inbound["settings"]=new {clients=new[]{new {password=secret}}};
            var stream=new D{{"network",method},{"security","tls"},{"tlsSettings",new {certificates=new[]{cert}}}};
            if(method=="ws")stream["wsSettings"]=new {path="/j0vp"};
            if(method=="httpupgrade")stream["httpupgradeSettings"]=new {path="/j0vp"};
            if(method=="grpc")stream["grpcSettings"]=new {serviceName="j0vp"};
            if(method=="xhttp")stream["xhttpSettings"]=new {path="/j0vp"};
            inbound["streamSettings"]=stream;
        }else if(type=="hysteria"){
            inbound["settings"]=new {version=2,clients=new[]{new {auth=secret}}};
            inbound["streamSettings"]=new {network="hysteria",security="tls",hysteriaSettings=new {version=2},
                tlsSettings=new {certificates=new[]{cert},alpn=new[]{"h3"}}};
        }else throw new InvalidOperationException();
        // Both outbounds are blackholes. Only the specified localhost port elicits the sentinel response.
        return Codec.Write(new {log=new {loglevel="none"},inbounds=new[]{inbound},
            routing=new {rules=new[]{new {type="field",ip=new[]{"127.0.0.1/32"},port=targetPort.ToString(),outboundTag="local"}}},
            outbounds=new object[]{new {protocol="blackhole",tag="deny"},new {protocol="blackhole",tag="local",settings=new {response=new {type="http"}}}}});
    }
    static void ProtocolRoundTrip(string type,string method){
        bool udp=type=="hysteria";
        int port=udp?UdpPort():Port();
        string target="127.0.0.1:"+port;
        string secret=RelaySecret;
        string url;
        if(type=="trojan"){
            url="trojan://"+Uri.EscapeDataString(secret)+"@"+target+"?security=tls&sni=localhost&type="+method+"&host=localhost&path=%2Fj0vp&serviceName=j0vp";
        }else if(type=="hysteria"){
            url="hy2://"+Uri.EscapeDataString(secret)+"@"+target+"/?sni=localhost&insecure=0";
        }else if(method.StartsWith("2022-")){
            secret=TestKey(method.Contains("128")?16:32);
            url="ss://"+method+":"+Uri.EscapeDataString(secret)+"@"+target;
        }else url=SIP002(method,secret,target);
        var profile=new Server(url);
        Check(profile.Host=="127.0.0.1" && profile.Port==port,"Unexpected relay destination");
        var outbound=Codec.Read<D>(Codec.Write(profile.Outbound("127.0.0.1")));
        D cert=type=="shadowsocks"?null:TestCertificate();
        if(cert!=null)TrustTestCertificate(outbound,cert);
        string relayCfg=RelayConfig(type,method,secret,port,cert);
        Validate(Core.Xray,relayCfg);
        using(var relay=new Core())using(var client=new Core()){
            relay.Start(Core.Xray,relayCfg);
            if(udp)AwaitUdp(relay,port);else relay.WaitPort(port);
            int local=Port();
            client.Start(Core.Xray,Plans.Xray(outbound,local));
            client.WaitPort(local);
            RelayResponse(local,false);
            RelayResponse(local,true);
        }
    }
    static void ProtocolScenarios(){
        Test("Mixed VLESS, Trojan, Shadowsocks and Hysteria2 subscriptions",ImportProtocols);
        Test("Trojan TLS profile encoding and transport validation",TrojanProfiles);
        Test("Shadowsocks SIP002 and 2022 profiles",ShadowsocksProfiles);
        Test("Hysteria2 aliases, credentials and TLS settings",HysteriaProfiles);
        Test("Malformed and insecure protocol profiles rejected",InvalidProfiles);
        foreach(string transport in new[]{"tcp","ws","grpc","httpupgrade","xhttp"})
            Test("Trojan TLS over "+transport+" (HTTP and SOCKS5, loopback)",delegate{ProtocolRoundTrip("trojan",transport);});
        foreach(string method in new[]{"aes-128-gcm","aes-256-gcm","chacha20-ietf-poly1305","xchacha20-ietf-poly1305","2022-blake3-aes-128-gcm","2022-blake3-aes-256-gcm","2022-blake3-chacha20-poly1305"})
            Test("Shadowsocks "+method+" (HTTP and SOCKS5, loopback)",delegate{ProtocolRoundTrip("shadowsocks",method);});
        Test("Hysteria2 over QUIC (HTTP and SOCKS5, loopback)",delegate{ProtocolRoundTrip("hysteria","hysteria");});
    }
}
}
