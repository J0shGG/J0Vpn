using System;
using System.Diagnostics;
using System.Net;
using System.Net.Cache;
using System.Net.Security;
using System.Threading;

namespace J0Vpn {
// Explicit user action only. Test the selected outbound through this session's local proxy.
// No device identifiers, cookies, account credentials, profile data or external IP services.
internal static class ConnectionProbe {
    // Only fixed public HTTPS origins, never a URL from a profile or subscription.
    static readonly string[] hosts={"github.com","www.microsoft.com","www.cloudflare.com"};
    public static string Host(int target){
        if(target<0||target>=hosts.Length)throw new ArgumentOutOfRangeException("target");
        return hosts[target];
    }
    public static HttpWebRequest Build(int port,string password,int target=0){
        if(port<1024||port>65535)throw new ArgumentOutOfRangeException("port");
        var local=new Uri("http://127.0.0.1:"+port+"/");
        var proxy=new WebProxy(local,false);
        if(!String.IsNullOrEmpty(password))
            proxy.Credentials=new NetworkCredential("j0vp",password);
        var req=(HttpWebRequest)WebRequest.Create("https://"+Host(target)+"/");
        req.Proxy=proxy;
        if(req.Proxy.IsBypassed(req.RequestUri)||req.Proxy.GetProxy(req.RequestUri)!=local)
            throw new InvalidOperationException();
        req.Method="HEAD";
        req.UserAgent="J0Vpn/0.3.2";
        req.AllowAutoRedirect=false;
        req.KeepAlive=false;
        req.MaximumResponseHeadersLength=64;
        req.ConnectionGroupName=Guid.NewGuid().ToString("N");
        req.Timeout=10000;
        req.ReadWriteTimeout=8000;
        req.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
        req.ServerCertificateValidationCallback=(s,c,chain,errors)=>errors==SslPolicyErrors.None;
        return req;
    }
    internal static Preferences TrialSettings(Preferences prefs,int port){
        return new Preferences{Mode=3,Port=port,Family=prefs.Family,Lookup=prefs.Lookup,ProbeTarget=prefs.ProbeTarget,Fragment=prefs.Fragment};
    }
    public static long Trial(Server selected,Preferences prefs,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        // Bind a temporary authenticated TCP-only proxy. Session checks the port owner
        // before any request. Never enable TUN, a system proxy or an external listener.
        var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
        int port;
        try{
            listener.ExclusiveAddressUse=true;
            listener.Start();
            port=((IPEndPoint)listener.LocalEndpoint).Port;
        }finally{listener.Stop();}
        var options=TrialSettings(prefs,port);
        using(var temporary=new Session()){
            cancel.ThrowIfCancellationRequested();
            temporary.Start(options,selected);
            cancel.ThrowIfCancellationRequested();
            var req=temporary.PrepareProbe(options.ProbeTarget);
            using(cancel.Register(()=>req.Abort()))return Run(req);
        }
    }
    public static long Run(HttpWebRequest req){
        var watch=Stopwatch.StartNew();
        try{
            using(var timeout=new Timer(o=>req.Abort(),null,12000,Timeout.Infinite))
            using(var res=(HttpWebResponse)req.GetResponse()){
                if((int)res.StatusCode>=200&&(int)res.StatusCode<400)return watch.ElapsedMilliseconds;
            }
        }catch(WebException e){if(e.Response!=null)e.Response.Close();}
        return -1;
    }
}
}
