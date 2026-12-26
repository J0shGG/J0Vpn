using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

using System.Threading.Tasks;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
static partial class Tests {
    // Loopback only. Forward bytes unchanged. Count TLS handshake records, not
    // TCP reads or segments, and retain only the lengths of those records.
    sealed class HelloObserver : IDisposable {
        readonly TcpListener input=new TcpListener(IPAddress.Loopback,0);
        readonly int target;
        readonly List<TcpClient> peers=new List<TcpClient>();
        readonly Task worker;
        volatile bool stopping;
        readonly object gate=new object();
        public volatile int[] Records;
        public int Port {get{return ((IPEndPoint)input.LocalEndpoint).Port;}}
        public HelloObserver(int port){
            target=port;input.Start();
            worker=Task.Run(async delegate{
                while(!stopping){
                    TcpClient from;
                    try{from=await input.AcceptTcpClientAsync();}
                    catch(ObjectDisposedException){return;}
                    catch(SocketException){if(stopping)return;throw;}
                    lock(gate){
                        if(stopping){from.Dispose();return;}
                        peers.Add(from);
                    }
                    Serve(from);
                }
            });
        }
        public string Error;
        async void Serve(TcpClient from){
            try{
                using(from)using(var to=new TcpClient()){
                    lock(gate){if(stopping)return;peers.Add(to);}
                    await to.ConnectAsync(IPAddress.Loopback,target);
                    var front=from.GetStream();var back=to.GetStream();
                    front.ReadTimeout=5000;
                    var lengths=new List<int>();
                    int remaining=0;
                    do{
                        byte[] header=Receive(front,5);
                        int size=header[3]*256+header[4];
                        if(header[0]!=22 || size<4 || size>16384 || lengths.Count>=8)
                            throw new InvalidDataException();
                        byte[] record=Receive(front,size);
                        if(lengths.Count==0){
                            if(record[0]!=1)throw new InvalidDataException();
                            remaining=4+record[1]*65536+record[2]*256+record[3];
                        }
                        remaining-=size;
                        lengths.Add(size);
                        if(remaining<=0){lock(gate){if(Records==null)Records=lengths.ToArray();}}
                        Send(back,header);Send(back,record);
                    }while(remaining>0);
                    await Task.WhenAny(front.CopyToAsync(back),back.CopyToAsync(front));
                }
            }catch(Exception e){if(!stopping && Records==null)Error=e.GetType().Name;}
        }
        public void Dispose(){
            stopping=true;input.Stop();
            lock(gate){foreach(var peer in peers)peer.Dispose();}
            worker.Wait(2000);
        }
    }

    static void CheckFragmentPlan(){
        var v=new Server(Prefix+"security=tls&type=tcp");
        var outbound=v.Outbound("127.0.0.1");
        string original=Codec.Write(outbound);
        Check(Plans.CanFragment(v) && !Plans.CanFragment(null),"Profile compatibility");
        foreach(int i in new[]{1,2,0}){
            var cfg=Codec.Read<D>(Plans.Xray(outbound,10999,Password,false,i));
            D single=Rows(cfg,"outbounds").Cast<D>().Single();
            Check((string)single["protocol"]=="vless" && !cfg.ContainsKey("routing"),"Extra route");
            var stream=(D)single["streamSettings"];
            Check(stream.ContainsKey("finalmask")== (i!=0),"Wrong fragmentation state");
            Check(!stream.ContainsKey("sockopt") && Codec.Write(outbound)==original,"Outbound was mutated");
        }
        foreach(int i in new[]{-1,3})RejectRange(delegate{Plans.Xray(outbound,10999,null,true,i);});
        foreach(string link in new[]{
            "hy2://demo@127.0.0.1:4443?sni=localhost",
            SIP002("aes-128-gcm","demo","127.0.0.1:443"),
            Prefix+"security=tls&type=xhttp&alpn=h3",
            Prefix+"security=tls&type=ws&flow=xtls-rprx-vision",
            Prefix+"security=tls&type=tcp&encryption=other",
            Prefix+"security=tls&type=xhttp&mode=packet-up",
            Prefix+"security=reality&type=grpc&sni=localhost&pbk=AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA"}){
            var profile=new Server(link);
            Check(!Plans.CanFragment(profile),"Unsupported transport accepted");
            Reject(delegate{Plans.Xray(profile.Outbound("127.0.0.1"),10999,Password,true,1);});
        }
        Reject(delegate{Plans.Xray(new {protocol="freedom"},10999,null,true,2);});
    }

    static string RealityTestRelay(int port,int target,int destination,string id,string sid,string privateKey,D cert,string flow){
        var tls=new {listen="127.0.0.1",tag="tls",port=target,protocol="vless",
            settings=new {clients=new[]{new {id=Guid.NewGuid().ToString()}},decryption="none"},
            streamSettings=new {network="tcp",security="tls",
                tlsSettings=new {minVersion="1.3",alpn=new[]{"h2","http/1.1"},certificates=new[]{cert}}}};
        var relay=new {listen="127.0.0.1",tag="relay",port=port,protocol="vless",
            settings=new {clients=new[]{new {id=id,flow=flow}},decryption="none"},
            streamSettings=new {network="tcp",security="reality",
                realitySettings=new {target="127.0.0.1:"+target,serverNames=new[]{"localhost"},
                    privateKey=privateKey,shortIds=new[]{sid}}}};
        return Codec.Write(new {log=new {loglevel="none"},inbounds=new object[]{tls,relay},
            routing=new {rules=new[]{new {type="field",inboundTag=new[]{"relay"},ip=new[]{"127.0.0.1/32"},port=destination.ToString(),outboundTag="local"}}},
            outbounds=new object[]{new {protocol="blackhole",tag="deny"},new {protocol="blackhole",tag="local",settings=new {response=new {type="http"}}}}});
    }

    static void FragmentRoundTrip(string type,string transport,bool reality,bool fail,string flow=""){
        var trap=new TcpListener(IPAddress.Loopback,0);trap.Start();
        try{
            int relayPort=Port(),target=Port(),destination=((IPEndPoint)trap.LocalEndpoint).Port;
            while(target==relayPort)target=Port();
            var cert=TestCertificate();
            string id=Guid.NewGuid().ToString(),sid="0102030405060708",privateKey="",publicKey="";
            if(reality)FreshRealityPair(out privateKey,out publicKey);
            using(var relay=new Core()){
                Func<int,string> link=port=>type+"://"+id+"@127.0.0.1:"+port+"?sni=localhost&type="+transport+(flow==""?"":"&flow="+flow)+
                    (reality?"&security=reality&pbk="+publicKey+"&sid="+sid:
                        "&security=tls&host=localhost&path=%2Fj0vp&serviceName=j0vp");
                var profile=new Server(link(relayPort));
                Check(Plans.CanFragment(profile),"Expected compatible profile");
                string config;
                if(reality)config=RealityTestRelay(relayPort,target,destination,id,sid,privateKey,cert,flow);
                else if(type=="trojan")config=RelayConfig(type,transport,id,relayPort,cert,destination);
                else {
                    var endpoint=profile;
                    config=ServerSide(endpoint,cert,endpoint.Outbound(endpoint.Host));
                    if(flow!=""){
                        var server=Codec.Read<D>(config);
                        var inbound=Rows(server,"inbounds").Cast<D>().Single();
                        var user=Rows((D)inbound["settings"],"clients").Cast<D>().Single();
                        user["flow"]=flow;
                        config=Codec.Write(server);
                    }
                }
                relay.Start(Core.Xray,config);relay.WaitPort(relayPort);
                if(reality)relay.WaitPort(target);
                foreach(int mode in fail?new[]{1}:new[]{0,1,2}){
                    using(var sample=new HelloObserver(relayPort))using(var client=new Core()){
                        var localProfile=new Server(link(sample.Port));
                        var outbound=localProfile.Outbound("127.0.0.1");
                        if(!reality)TrustTestCertificate(outbound,fail?TestCertificate():cert);
                        int local=Port();
                        string plan=Plans.Xray(outbound,local,Password,false,mode);
                        client.Start(Core.Xray,plan);client.WaitPort(local);
                        CheckRoute(local,trap,Password,fail?Expected.Refused:Expected.Relay);
                        var records=sample.Records;
                        Check(records!=null,"Missing ClientHello "+sample.Error);

                        Check(mode==0?records.Length==1:records.Length==(mode==1?2:4) &&
                            records.Take(records.Length-1).All(n=>n==(mode==1?128:64)),"Incorrect TLS record lengths");
                    }
                }
            }
        }finally{trap.Stop();}
    }

    static void FragmentScenarios(){
        Test("TLS fragmentation compatibility and configuration boundaries",CheckFragmentPlan);
        foreach(string type in new[]{"vless","trojan"})foreach(string transport in new[]{"tcp","ws","grpc","httpupgrade","xhttp"})
            Test(type+" "+transport+" TLS record boundaries (loopback)",delegate{FragmentRoundTrip(type,transport,false,false);});
        Test("TLS and REALITY with and without Vision (loopback)",delegate{
            FragmentRoundTrip("vless","tcp",true,false);
            FragmentRoundTrip("vless","tcp",true,false,"xtls-rprx-vision");
            FragmentRoundTrip("vless","tcp",false,false,"xtls-rprx-vision");
        });
        Test("TLS fragmentation rejects an untrusted relay (loopback)",delegate{FragmentRoundTrip("trojan","tcp",false,true);});
    }
}
}
