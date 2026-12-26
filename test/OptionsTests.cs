using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
static partial class Tests {
    static IEnumerable Rows(D parent,string key) {return (IEnumerable)parent[key];}
    static void CheckTunnelOptions(){
        string[] ips={"1.1.1.1","9.9.9.9","8.8.8.8"};
        string[] names={"cloudflare-dns.com","dns.quad9.net","dns.google"};
        for(int i=0;i<ips.Length;i++)foreach(int mtu in new[]{1280,1400,1500}){
            string cfg=Plans.Tunnel(10999,"192.0.2.5",0,1,new[]{App},Password,i,mtu);
            D plan=Codec.Read<D>(cfg), dns=(D)plan["dns"];
            D resolver=Rows(dns,"servers").Cast<D>().Single(), tls=(D)resolver["tls"];
            Check((string)resolver["type"]=="https" && (string)resolver["server"]==ips[i] &&
                (string)resolver["detour"]=="vpn" && (string)dns["final"]==(string)resolver["tag"],
                "Unexpected DNS destination");
            Check((bool)tls["enabled"] && (string)tls["server_name"]==names[i] &&
                (!tls.ContainsKey("insecure") || !(bool)tls["insecure"]),"Expected verified DoH server");
            var rule=Rows((D)plan["route"],"rules").Cast<D>().First();
            Check((string)rule["action"]=="hijack-dns" && (int)rule["port"]==53,"DNS interception priority");
            var tun=Rows(plan,"inbounds").Cast<D>().Single();
            Check((int)tun["mtu"]==mtu && (bool)tun["strict_route"] && (bool)tun["auto_route"],"TUN settings");
            Validate(Core.Box,cfg); // configuration check only, no TUN creation
        }
    }
    static void RejectRange(Action run){
        try{run();}catch(ArgumentOutOfRangeException){return;}
        throw new Exception("Invalid TUN option accepted");
    }
    static void InvalidTunnelOptions(){
        foreach(int bad in new[]{-1,3}){
            RejectRange(delegate{Plans.Tunnel(10999,"192.0.2.5",0,0,new string[0],Password,bad,1400);});
            RejectRange(delegate{Plans.Tunnel(10999,"192.0.2.5",bad,0,new string[0],Password,0,1400);});
        }
        Reject(delegate{Plans.Tunnel(10999,"192.0.2.5",0,3,new string[0],Password);});
        foreach(int bad in new[]{-1,4}){
            RejectRange(delegate{Plans.Tunnel(10999,"192.0.2.5",0,bad,new string[0],Password,0,1400);});
        }
        foreach(int mtu in new[]{-1,0,1279,1499,1501})
            RejectRange(delegate{Plans.Tunnel(10999,"192.0.2.5",0,0,new string[0],Password,0,mtu);});
        foreach(string invalid in new[]{"not-a-path.exe",@"\\example\share\game.exe",@"C:\app.txt","C:\\a\nb.exe"})
            Reject(delegate{Plans.Tunnel(10999,"192.0.2.5",0,1,new[]{invalid},Password);});
        Reject(delegate{Plans.Tunnel(10999,"192.0.2.5",0,2,Enumerable.Repeat(App,101),Password);});
    }
    static string BasicHeader(string login,string password){
        return "Proxy-Authorization: Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(login+":"+password))+"\r\n";
    }
    static void BasicDenial(int proxy,string login,string password){
        var target=new TcpListener(IPAddress.Loopback,0);
        target.Start();
        try{
            string host="127.0.0.1:"+((IPEndPoint)target.LocalEndpoint).Port;
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,proxy);
                using(var stream=client.GetStream()){
                    stream.ReadTimeout=3000;stream.WriteTimeout=3000;
                    string request="GET http://"+host+"/j0vp HTTP/1.1\r\nHost: "+host+"\r\n"+
                        BasicHeader(login,password)+"Connection: close\r\n\r\n";
                    Send(stream,Encoding.ASCII.GetBytes(request));
                    using(var reader=new StreamReader(stream,Encoding.ASCII)){
                        string response=reader.ReadLine();
                        Check(response!=null && response.Contains(" 407 "),"Expected proxy auth challenge, received "+response);
                        Check(!target.Pending(),"Proxy opened destination before validating credentials");
                    }
                }
            }
        }finally{target.Stop();}
    }
    static void HttpBasic(){
        int proxy=Port();
        using(var core=new Core()){
            core.Start(Core.Xray,Plans.Xray(new {protocol="freedom"},proxy,Password));
            core.WaitPort(proxy);
            Exchange(proxy,false,Password);
            BasicDenial(proxy,"j0vp",Password+"-wrong");
            BasicDenial(proxy,"other",Password);
            Exchange(proxy,false,Password);
        }
    }
    static void OptionsScenarios(){
        Test("HTTP Basic success, incorrect password and incorrect username on loopback",HttpBasic);
        Test("DoH and MTU options, 3 resolvers x 3 MTU values, sing-box check only",CheckTunnelOptions);
        Test("Invalid DNS, MTU, stack, routing and process list rejected",InvalidTunnelOptions);
    }
}
}
