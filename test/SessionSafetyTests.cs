using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;

namespace J0Vpn {
// Standalone, synthetic tests. Does not read the user's settings, write the registry,
// request elevation, create a TUN device or contact remote services.
static class SessionSafetyTests {
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Check(bool ok,string message){
        if(!ok)throw new Exception(message);
    }
    static int Port(){
        for(int i=0;i<8;i++){
            var listener=new TcpListener(IPAddress.Loopback,0);
            try{
                listener.Start();
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                using(var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,port)))return port;
            }catch(SocketException){}finally{listener.Stop();}
        }
        throw new Exception("No test port available");
    }
    static bool Bound(int port,bool udp){
        var ip=IPGlobalProperties.GetIPGlobalProperties();
        var rows=udp?ip.GetActiveUdpListeners():ip.GetActiveTcpListeners();
        var found=rows.Where(r=>r.Port==port).ToArray();
        Check(found.All(x=>IPAddress.Loopback.Equals(x.Address)),"Unexpected non-loopback listener");
        return found.Length>0;
    }
    static void Closed(int port){
        for(int i=0;i<100;i++){
            if(!Bound(port,false) && !Bound(port,true))return;
            Thread.Sleep(30);
        }
        throw new Exception("Listener survived shutdown");
    }
    static int Associate(Stream stream,bool enabled){
        stream.ReadTimeout=2000;
        stream.Write(new byte[]{5,1,2},0,3);
        Check(stream.ReadByte()==5 && stream.ReadByte()==2,"SOCKS auth method");
        byte[] creds=System.Text.Encoding.ASCII.GetBytes("synthetic-test-secret");
        stream.Write(new byte[]{1,4,106,48,118,112,(byte)creds.Length},0,7);
        stream.Write(creds,0,creds.Length);
        Check(stream.ReadByte()==1 && stream.ReadByte()==0,"SOCKS auth response");
        stream.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
        int ver=stream.ReadByte();
        int reply=ver<0?-1:stream.ReadByte();
        if(!enabled)Check(ver==5 && reply==7,"UDP command was not explicitly rejected");
        if(reply!=0)return 0;
        Check(ver==5 && stream.ReadByte()==0 && stream.ReadByte()==1,"UDP ASSOCIATE response");
        var addr=new byte[4];
        for(int i=0;i<addr.Length;i++)addr[i]=(byte)stream.ReadByte();
        int port=stream.ReadByte()*256+stream.ReadByte();
        Check(new IPAddress(addr).Equals(IPAddress.Loopback),"UDP address is not local");
        return port;
    }
    static void Bindings(){
        foreach(bool udp in new[]{false,true}){
            int port=Port();
            using(var core=new Core()){
                core.Start(Core.Xray,Plans.Xray(new {protocol="blackhole"},port,"synthetic-test-secret",udp));
                core.WaitPort(port);
                Check(core.OwnsListener(port) && Bound(port,false),"Missing local TCP socket");
                Check(!Bound(port,true),"Unexpected fixed UDP listener");
                int dynamicPort;
                using(var client=new TcpClient()){
                    client.Connect(IPAddress.Loopback,port);
                    dynamicPort=Associate(client.GetStream(),udp);
                    Check(udp ? dynamicPort>0 && Bound(dynamicPort,true) : dynamicPort==0, "UDP listener behavior, expected udp="+udp);
                }
                if(dynamicPort>0){
                    for(int i=0;i<80 && Bound(dynamicPort,true);i++)Thread.Sleep(30);
                    Check(!Bound(dynamicPort,true),"UDP socket outlived its control stream");
                }
                core.Dispose();
            }
            Closed(port);
        }
    }
    static void SessionFailure(){
        int port=Port();
        using(var session=new Session()){
            // Inject a local discard outbound rather than loading or dialing a profile.
            var type=typeof(Session);
            var core=(Core)type.GetField("x",Private).GetValue(session);
            core.Start(Core.Xray,Plans.Xray(new {protocol="blackhole"},port,"synthetic-test-secret",false));
            core.WaitPort(port);
            type.GetField("localPort",Private).SetValue(session,port);
            type.GetField("localPassword",Private).SetValue(session,"synthetic-test-secret");
            type.GetField("passwordVisible",Private).SetValue(session,true);
            Check(session.Alive && session.LocalPassword.Length>0,"Live session state");
            var child=(Process)typeof(Core).GetField("proc",Private).GetValue(core);
            child.Kill();
            Check(child.WaitForExit(3000),"Child did not exit");
            Closed(port);
            var other=new TcpListener(IPAddress.Loopback,port);
            try{
                other.Start();
                Check(!session.Alive && !session.TunnelHeld && session.LocalPassword=="","Stale session state after child exit");
                bool blocked=false;
                try{session.PrepareProbe();}catch(Notice){blocked=true;}
                Check(blocked,"Probe prepared against a replacement listener");
            }finally{other.Stop();}
        }
    }
    static int Worker(int port){
        using(var core=new Core()){
            core.Start(Core.Xray,Plans.Xray(new {protocol="blackhole"},port,"synthetic-test-secret",false));
            core.WaitPort(port);
            Console.WriteLine("ready");
            Console.Out.Flush();
            // The test runner terminates this worker without giving it a chance to call Dispose.
            Thread.Sleep(12000);
        }
        return 2;
    }
    static void ParentFailure(){
        int port=Port();
        var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--job-worker "+port){
            UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true
        };
        using(var worker=Process.Start(info)){
            try{
                var result=worker.StandardOutput.ReadLineAsync();
                Check(result.Wait(8000) && result.Result=="ready" && Bound(port,false),"Worker did not start");
            }finally{
                if(!worker.HasExited)worker.Kill();
                Check(worker.WaitForExit(3000),"Worker did not exit");
            }
        }
        Closed(port);
    }
    static void RestoreGuard(){
        const string endpoint="127.0.0.1:21111";
        var journal=new ProxyState{Enabled=0,Endpoint=endpoint};
        Check(journal.CanRestore(endpoint),"Recovery of our own proxy was rejected");
        Check(!journal.CanRestore("127.0.0.1:21112"),"Would overwrite another proxy");
        journal.Enabled=-1;Check(journal.CanRestore(endpoint),"Missing original value not supported");
        journal.Enabled=1;Check(!journal.CanRestore(endpoint),"Would re-enable a proxy");
        journal.Enabled=0;
        foreach(string value in new[]{"localhost:23","127.0.0.1:65536","127.0.0.1:1","192.0.2.5:2001",null}){
            journal.Endpoint=value;Check(!journal.CanRestore(value),"Unexpected recovery endpoint");
        }
    }
    static void Staging(){
        string previous=Store.Folder;
        string folder=Path.Combine(Path.GetTempPath(),"J0Vpn-safety-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Store.Folder=folder;
        string suffix=Guid.NewGuid().ToString("N");
        string[] names={"settings.dat."+suffix,"proxy.dat."+suffix,"other.dat."+suffix,"settings.dat.notes","settings.dat."+Guid.NewGuid().ToString("N")};
        try{
            for(int i=0;i<names.Length;i++){
                string file=Path.Combine(folder,names[i]);
                File.WriteAllText(file,"test");
                if(i!=names.Length-1)File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-2));
            }
            Store.Save("settings",new Preferences{English=true});
            Check(Store.Load<Preferences>("settings").English,"Valid settings lost during cleanup");
            for(int i=0;i<names.Length;i++)
                Check(File.Exists(Path.Combine(folder,names[i]))==(i>=2),"Staging selection failed");
        }finally{
            Store.Folder=previous;
            foreach(string name in names)File.Delete(Path.Combine(folder,name));
            File.Delete(Path.Combine(folder,"settings.dat"));
            Directory.Delete(folder);
        }
    }
    static void SubscriptionEncoding(){
        const string text="Проверка UTF-8";
        using(var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)))
            Check(Subscription.ReadText(stream)==text,"Valid UTF-8 was not preserved");
        foreach(var bytes in new[]{new byte[]{0xC3,0x28},new byte[]{0xF0,0x9F,0x92},new byte[2000001]}){
            bool rejected=false;
            try{using(var stream=new MemoryStream(bytes))Subscription.ReadText(stream);}
            catch(Notice){rejected=true;}
            Check(rejected,"Invalid UTF-8 or oversized subscription accepted");
        }
    }
    public static int Main(string[] args){
        try{
            if(args.Length==2 && args[0]=="--job-worker")return Worker(int.Parse(args[1]));
            foreach(Action test in new Action[]{Bindings,SessionFailure,ParentFailure,RestoreGuard,Staging,SubscriptionEncoding}){
                test();Console.WriteLine("PASS  "+test.Method.Name);
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
}
