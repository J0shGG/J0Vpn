using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace J0Vpn {
// RX is traffic delivered by Xray to local applications; TX is traffic accepted
// from them. These are Xray inbound payload bytes, not device-wide NIC counters.
public sealed class TransferRate {
    public static readonly TransferRate Unavailable=new TransferRate(false,0,0,0,0);
    internal TransferRate(bool available,double rx,double tx,long totalRx,long totalTx){
        Available=available;RxBytesPerSecond=rx;TxBytesPerSecond=tx;TotalRxBytes=totalRx;TotalTxBytes=totalTx;
    }
    public bool Available {get;private set;}
    public double RxBytesPerSecond {get;private set;}
    public double TxBytesPerSecond {get;private set;}
    public long TotalRxBytes {get;private set;}
    public long TotalTxBytes {get;private set;}
    public string RxText(bool english){return TransferFormat.Rate(RxBytesPerSecond,english);}
    public string TxText(bool english){return TransferFormat.Rate(TxBytesPerSecond,english);}
}

public static class TransferFormat {
    public static string Rate(double bytesPerSecond,bool english=false){
        if(Double.IsNaN(bytesPerSecond) || Double.IsInfinity(bytesPerSecond) || bytesPerSecond<0)bytesPerSecond=0;
        string[] units=english?new[]{"B/s","KB/s","MB/s","GB/s","TB/s"}:new[]{"Б/с","КБ/с","МБ/с","ГБ/с","ТБ/с"};
        int unit=0;
        while(bytesPerSecond>=1024 && unit<units.Length-1){bytesPerSecond/=1024;unit++;}
        string format=bytesPerSecond>=100 || unit==0?"0":bytesPerSecond>=10?"0.0":"0.00";
        return bytesPerSecond.ToString(format,english?CultureInfo.InvariantCulture:CultureInfo.GetCultureInfo("ru-RU"))+" "+units[unit];
    }
}

internal struct TransferCounters {
    internal long Rx,Tx;
    internal TransferCounters(long rx,long tx){Rx=rx;Tx=tx;}
}

internal static class TransferStats {
    const string RxName="inbound>>>j0vp-session>>>traffic>>>downlink";
    const string TxName="inbound>>>j0vp-session>>>traffic>>>uplink";
    internal static TransferCounters Parse(string json){
        if(String.IsNullOrWhiteSpace(json) || json.Length>65536)throw new FormatException("Invalid stats response.");
        var root=Codec.Read<Dictionary<string,object>>(json);
        object value;
        if(root==null || !root.TryGetValue("stat",out value))throw new FormatException("Missing stats.");
        var rows=value as System.Collections.IList;
        if(rows==null)throw new FormatException("Missing stats.");
        bool rx=false,tx=false;long received=0,sent=0;
        foreach(object row in rows){
            var item=row as Dictionary<string,object>;
            if(item==null || !item.TryGetValue("name",out value))continue;
            string name=value as string;
            if(name!=RxName && name!=TxName)continue;
            long bytes=0;
            if(item.TryGetValue("value",out value) && value!=null){
                try{bytes=Convert.ToInt64(value,CultureInfo.InvariantCulture);}catch(Exception e){throw new FormatException("Invalid counter.",e);}
                if(bytes<0)throw new FormatException("Negative counter.");
            }
            if(name==RxName){if(rx)throw new FormatException("Duplicate RX counter.");rx=true;received=bytes;}
            else{if(tx)throw new FormatException("Duplicate TX counter.");tx=true;sent=bytes;}
        }
        if(!rx || !tx)throw new FormatException("Incomplete session counters.");
        return new TransferCounters(received,sent);
    }
}

internal sealed class TransferRateWindow {
    bool primed;
    long timestamp,rx,tx;
    internal TransferRate Update(TransferCounters current,long now){
        double receive=0,send=0;
        if(primed){
            double seconds=(now-timestamp)/(double)Stopwatch.Frequency;
            if(seconds>0 && current.Rx>=rx && current.Tx>=tx){
                receive=(current.Rx-rx)/seconds;send=(current.Tx-tx)/seconds;
            }
        }
        primed=true;timestamp=now;rx=current.Rx;tx=current.Tx;
        return new TransferRate(true,receive,send,current.Rx,current.Tx);
    }
    internal void Reset(){primed=false;timestamp=rx=tx=0;}
}

public sealed class TransferMonitor : IDisposable {
    readonly object sync=new object();
    TransferWorker worker;
    TransferRate latest=TransferRate.Unavailable;

    internal void Start(Session session){
        if(session==null)throw new ArgumentNullException("session");
        Start(session.SampleTransfer,1000);
    }
    // Internal injectable entry point keeps tests local and deterministic.
    internal void Start(Func<CancellationToken,string> query,int intervalMilliseconds){
        if(query==null)throw new ArgumentNullException("query");
        if(intervalMilliseconds<10 || intervalMilliseconds>5000)throw new ArgumentOutOfRangeException("intervalMilliseconds");
        Stop();
        var next=new TransferWorker(query,intervalMilliseconds,this);
        lock(sync){worker=next;latest=TransferRate.Unavailable;}
        next.Start();
    }
    public TransferRate Sample(){lock(sync)return latest;}
    void Accept(TransferWorker source,TransferRate value){
        lock(sync){if(worker==source)latest=value;}
    }
    public void Stop(){
        TransferWorker previous;
        lock(sync){previous=worker;worker=null;latest=TransferRate.Unavailable;}
        if(previous!=null)previous.Dispose();
    }
    public void Dispose(){Stop();}

    sealed class TransferWorker : IDisposable {
        readonly Func<CancellationToken,string> query;
        readonly int interval;
        readonly TransferMonitor owner;
        readonly CancellationTokenSource cancel=new CancellationTokenSource();
        readonly Thread thread;
        readonly TransferRateWindow window=new TransferRateWindow();
        internal TransferWorker(Func<CancellationToken,string> source,int delay,TransferMonitor target){
            query=source;interval=delay;owner=target;thread=new Thread(Run){IsBackground=true,Name="J0Vpn transfer statistics"};
        }
        internal void Start(){thread.Start();}
        void Run(){
            while(!cancel.IsCancellationRequested){
                try{
                    var counters=TransferStats.Parse(query(cancel.Token));
                    owner.Accept(this,window.Update(counters,Stopwatch.GetTimestamp()));
                }catch(OperationCanceledException){break;}
                catch{
                    window.Reset();owner.Accept(this,TransferRate.Unavailable);
                }
                try{if(cancel.Token.WaitHandle.WaitOne(interval))break;}catch(ObjectDisposedException){break;}
            }
        }
        public void Dispose(){
            cancel.Cancel();
            if(Thread.CurrentThread!=thread && !thread.Join(2000))return;
            cancel.Dispose();
        }
    }
}
}
