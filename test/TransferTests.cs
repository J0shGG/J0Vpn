using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace J0Vpn {
// Loopback-only synthetic tests. No remote endpoint, TUN, elevation, registry,
// system proxy, VPN profile or system network setting is used.
static class TransferTests {
    static string xray;
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static int Port(params int[] avoid){
        for(int i=0;i<20;i++){
            var listener=new TcpListener(IPAddress.Loopback,0);
            try{
                listener.ExclusiveAddressUse=true;listener.Start();
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                if(!avoid.Contains(port))return port;
            }finally{listener.Stop();}
        }
        throw new Exception("No loopback test port.");
    }
    static void Read(Stream stream,byte[] bytes){
        for(int offset=0;offset<bytes.Length;){
            int count=stream.Read(bytes,offset,bytes.Length-offset);
            if(count<=0)throw new EndOfStreamException();offset+=count;
        }
    }
    static void Config(){
        int proxy=Port(),stats=Port(proxy);
        string json=Plans.Xray(new {protocol="blackhole"},proxy,"private-test-password",false,0,stats);
        var root=Codec.Read<Dictionary<string,object>>(json);
        Check(root.ContainsKey("stats") && root.ContainsKey("api") && root.ContainsKey("policy") && root.ContainsKey("routing"),"Stats configuration is incomplete");
        var inbounds=((System.Collections.IList)root["inbounds"]).Cast<object>().ToArray();
        Check(inbounds.Length==2,"Expected session and stats inbounds");
        foreach(object row in inbounds){
            var inbound=(Dictionary<string,object>)row;
            Check((string)inbound["listen"]=="127.0.0.1","Non-loopback stats or proxy listener");
        }
        var session=(Dictionary<string,object>)inbounds[0];
        var control=(Dictionary<string,object>)inbounds[1];
        Check((string)session["tag"]=="j0vp-session" && (string)control["tag"]=="j0vp-stats","Unexpected inbound tags");
        Check((string)control["protocol"]=="dokodemo-door" && !root.ContainsKey("dns"),"Unexpected control plane");
        string plain=Plans.Xray(new {protocol="blackhole"},Port(),null,false);
        Check(!Codec.Read<Dictionary<string,object>>(plain).ContainsKey("api"),"Default configs should remain unchanged");
    }
    static void Parsing(){
        var counters=TransferStats.Parse("{\"stat\":[{\"name\":\"inbound>>>j0vp-session>>>traffic>>>uplink\",\"value\":123},{\"name\":\"inbound>>>j0vp-session>>>traffic>>>downlink\"},{\"name\":\"inbound>>>j0vp-stats>>>traffic>>>uplink\",\"value\":999}]}");
        Check(counters.Tx==123 && counters.Rx==0,"Stats names or zero values parsed incorrectly");
        foreach(string bad in new[]{"{}", "{\"stat\":[]}", "{\"stat\":[{\"name\":\"inbound>>>j0vp-session>>>traffic>>>uplink\",\"value\":-1}]}"}){
            bool rejected=false;try{TransferStats.Parse(bad);}catch(FormatException){rejected=true;}
            Check(rejected,"Malformed stats accepted");
        }
    }
    static void Formatting(){
        Check(TransferFormat.Rate(0,true)=="0 B/s","English zero format");
        Check(TransferFormat.Rate(1024,true)=="1.00 KB/s","English binary unit format");
        Check(TransferFormat.Rate(1536,false)=="1,50 КБ/с","Russian unit format");
        Check(TransferFormat.Rate(Double.NaN,true)=="0 B/s","Non-finite format guard");
    }
    static void Rates(){
        long f=Stopwatch.Frequency;var window=new TransferRateWindow();
        var first=window.Update(new TransferCounters(100,200),f);
        Check(first.Available && first.TotalRxBytes==100 && first.TotalTxBytes==200 && first.RxBytesPerSecond==0 && first.TxBytesPerSecond==0,"Bad baseline");
        var next=window.Update(new TransferCounters(600,1000),2*f);
        Check(next.RxBytesPerSecond==500 && next.TxBytesPerSecond==800,"Bad bytes/second calculation");
        next=window.Update(new TransferCounters(1100,1800),3*f);
        Check(next.RxBytesPerSecond==500 && next.TxBytesPerSecond==800,"Bad second interval");
        next=window.Update(new TransferCounters(10,20),4*f);
        Check(next.Available && next.RxBytesPerSecond==0 && next.TxBytesPerSecond==0 && next.TotalRxBytes==10,"Counter reset was not handled");
        window.Reset();
        next=window.Update(new TransferCounters(5000,7000),5*f);
        Check(next.RxBytesPerSecond==0 && next.TxBytesPerSecond==0,"Failure recovery needs a new baseline");
    }
    static string Json(long rx,long tx){
        return "{\"stat\":[{\"name\":\"inbound>>>j0vp-session>>>traffic>>>uplink\",\"value\":"+tx+"},{\"name\":\"inbound>>>j0vp-session>>>traffic>>>downlink\",\"value\":"+rx+"}]}";
    }
    static void Monitor(){
        int calls=0;
        using(var monitor=new TransferMonitor()){
            monitor.Start(token=>{int n=Interlocked.Increment(ref calls);return Json(n*1024,n*2048);},20);
            bool measured=false;
            for(int i=0;i<100 && !measured;i++){
                var rate=monitor.Sample();
                measured=rate.Available && rate.RxBytesPerSecond>0 && rate.TxBytesPerSecond>0;
                if(!measured)Thread.Sleep(20);
            }
            Check(measured,"Background monitor did not produce a rate");
            monitor.Stop();
            Check(!monitor.Sample().Available,"Stop did not clear the displayed rate");
            int stopped=calls;Thread.Sleep(100);
            Check(calls==stopped,"Worker survived Stop");
        }
    }

    sealed class Echo : IDisposable {
        readonly TcpListener listener;
        readonly Thread thread;
        internal int Port{get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
        internal Echo(){
            listener=new TcpListener(IPAddress.Loopback,0);listener.Start();thread=new Thread(Serve){IsBackground=true};thread.Start();
        }
        void Serve(){
            try{
                using(var client=listener.AcceptTcpClient())using(var stream=client.GetStream()){
                    byte[] buffer=new byte[16384];int count;
                    while((count=stream.Read(buffer,0,buffer.Length))>0)stream.Write(buffer,0,count);
                }
            }catch(ObjectDisposedException){}catch(SocketException){}catch(IOException){}
        }
        public void Dispose(){listener.Stop();thread.Join(1000);}
    }
    sealed class Engine : IDisposable {
        readonly Process process;
        internal int Id{get{return process.Id;}}
        internal Engine(string config){
            var info=new ProcessStartInfo(xray,"run -format json -c stdin:"){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            process=Process.Start(info);process.BeginOutputReadLine();process.BeginErrorReadLine();
            byte[] bytes=Encoding.UTF8.GetBytes(config);
            try{process.StandardInput.BaseStream.Write(bytes,0,bytes.Length);process.StandardInput.Close();}
            finally{Array.Clear(bytes,0,bytes.Length);}
        }
        internal void WaitPort(int port){
            for(int i=0;i<100 && !process.HasExited;i++){
                if(Core.OwnsPort(port,Id))return;Thread.Sleep(50);
            }
            throw new Exception("Synthetic Xray listener did not start.");
        }
        public void Dispose(){
            try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}
            process.WaitForExit(2000);process.Dispose();
        }
    }
    static void Socks(Stream stream,int target){
        stream.Write(new byte[]{5,1,0},0,3);byte[] reply=new byte[2];Read(stream,reply);
        Check(reply[0]==5 && reply[1]==0,"SOCKS no-auth negotiation failed");
        byte[] request={5,1,0,1,127,0,0,1,(byte)(target/256),(byte)(target%256)};
        stream.Write(request,0,request.Length);byte[] head=new byte[4];Read(stream,head);
        Check(head[0]==5 && head[1]==0,"SOCKS CONNECT failed");
        int length=head[3]==1?4:head[3]==4?16:-1;
        if(head[3]==3){byte[] size=new byte[1];Read(stream,size);length=size[0];}
        Check(length>0,"SOCKS reply address");Read(stream,new byte[length+2]);
    }
    static int[] XrayProcesses(){
        return Process.GetProcessesByName("xray").Where(p=>{
            try{return String.Equals(p.MainModule.FileName,xray,StringComparison.OrdinalIgnoreCase);}catch{return false;}
        }).Select(p=>p.Id).ToArray();
    }
    static void LiveCounters(){
        int proxy=Port(),stats=Port(proxy);
        using(var echo=new Echo())using(var engine=new Engine(Plans.Xray(new {protocol="freedom"},proxy,null,false,0,stats))){
            engine.WaitPort(proxy);engine.WaitPort(stats);
            const int size=256*1024;
            using(var client=new TcpClient()){
                client.Connect(IPAddress.Loopback,proxy);client.NoDelay=true;var stream=client.GetStream();
                stream.ReadTimeout=5000;stream.WriteTimeout=5000;Socks(stream,echo.Port);
                byte[] sent=new byte[size];for(int i=0;i<sent.Length;i++)sent[i]=(byte)i;
                stream.Write(sent,0,sent.Length);byte[] received=new byte[size];Read(stream,received);
                Check(sent.SequenceEqual(received),"Loopback echo payload changed");
            }
            TransferCounters counters=new TransferCounters();
            for(int i=0;i<40;i++){
                string response=Core.QueryStats(xray,stats);
                try{counters=TransferStats.Parse(response);}catch(Exception e){throw new Exception("Stats response: "+response,e);}
                if(counters.Rx>=size && counters.Tx>=size)break;Thread.Sleep(50);
            }
            Check(counters.Tx>=size,"Xray TX does not include the uploaded payload: "+counters.Tx);
            Check(counters.Rx>=size,"Xray RX does not include the downloaded payload: "+counters.Rx);
            Console.WriteLine("INFO  Synthetic payload counters: RX="+counters.Rx+", TX="+counters.Tx);
        }
        Thread.Sleep(100);
        Check(XrayProcesses().Length==0,"Xray or stats query process survived the test");
    }
    static void QueryCancellation(){
        var server=new TcpListener(IPAddress.Loopback,0);server.Start();
        int port=((IPEndPoint)server.LocalEndpoint).Port;
        var accept=new Thread(()=>{try{using(server.AcceptTcpClient())Thread.Sleep(3000);}catch{}}){IsBackground=true};accept.Start();
        try{
            using(var cancel=new CancellationTokenSource(200)){
                var watch=Stopwatch.StartNew();bool stopped=false;
                try{Core.QueryStats(xray,port,cancel.Token);}catch(OperationCanceledException){stopped=true;}catch(IOException){stopped=true;}
                Check(stopped && watch.ElapsedMilliseconds<2000,"Stats query cancellation did not stop the helper");
            }
        }finally{server.Stop();accept.Join(1000);}
        Thread.Sleep(100);Check(XrayProcesses().Length==0,"Cancelled stats query left a process behind");
    }
    public static int Main(string[] args){
        try{
            if(args.Length!=1)throw new ArgumentException("Pass the workspace-local xray.exe path.");
            xray=Path.GetFullPath(args[0]);
            Check(File.Exists(xray) && String.Equals(Path.GetFileName(xray),"xray.exe",StringComparison.OrdinalIgnoreCase),"Missing test xray.exe");
            foreach(Action test in new Action[]{Config,Parsing,Formatting,Rates,Monitor,LiveCounters,QueryCancellation}){
                test();Console.WriteLine("PASS  "+test.Method.Name);
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
}
