package app.j0vpn;

import android.app.PendingIntent;
import android.content.Intent;
import android.net.VpnService;
import android.os.ParcelFileDescriptor;
import android.os.SystemClock;
import android.system.Os;
import android.system.OsConstants;
import android.system.StructTimeval;
import java.io.FileDescriptor;
import java.io.IOException;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import libXray.DialerController;
import libXray.LibXray;
import org.json.JSONObject;

/** All lifecycle methods are serialized by VpnController. */
final class CoreEngine implements AutoCloseable {
    private static volatile CoreEngine active;
    private static boolean initialized;
    private static final DialerController PROTECT=fd->{
        // libXray retains these callbacks across sessions. Only a VPN owns a TUN.
        CoreEngine current=active;
        return current!=null && fd>=0 && fd<=Integer.MAX_VALUE &&
                (current.proxy || current.service.protect((int)fd));
    };
    private VpnService service;
    private boolean proxy;
    private ParcelFileDescriptor tunnel;
    private InetAddress address;
    private int port;
    private boolean udp, started;

    private static void prepare(VpnService service){
        if(!initialized){
            go.Seq.setContext(service.getApplicationContext());
            LibXray.registerDialerController(PROTECT);
            LibXray.registerListenerController(PROTECT);
            initialized=true;
        }
    }
    private static JSONObject invoke(String method,String config) throws Exception {
        return TunnelConfig.response(LibXray.invoke(TunnelConfig.request(method,config)));
    }
    void start(VpnService service,Settings s,Profile profile,String password) throws Exception {
        if(active!=null || started || tunnel!=null)throw new IllegalStateException();
        proxy=s.proxy;
        if(!proxy && (s.policy<0||s.policy>2||s.apps.size()>100||(s.policy!=0&&s.apps.isEmpty())))
            throw new IllegalArgumentException("Invalid app selection");
        if(s.fragment!=0&&!profile.canFragment())throw new IllegalArgumentException("Fragment setting");
        address=NetworkAccess.resolve(profile.host);
        port=profile.port; udp="hysteria2".equals(profile.protocol);
        prepare(service);
        try{
            String config=proxy?TunnelConfig.proxy(profile,address.getHostAddress(),s.fragment,password)
                    :vpnConfig(service,s,profile);
            this.service=service;
            active=this;
            started=true;
            invoke("runXray",config);
            if(!running())throw new IOException("Network engine stopped");
        }catch(Exception|LinkageError failure){
            close();
            throw failure;
        }
    }
    private String vpnConfig(VpnService service,Settings s,Profile profile) throws Exception {
        VpnService.Builder b=service.new Builder();
        b.setSession("J0Vpn").setMtu(s.mtu).setBlocking(false)
                .addAddress("172.29.231.1",30).addAddress("fd8a:5c31:8::1",126)
                .addRoute("0.0.0.0",0).addRoute("::",0)
                .addDnsServer(TunnelConfig.resolver(s.dns));
        Intent open=new Intent(service,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        b.setConfigureIntent(PendingIntent.getActivity(service,1,open,PendingIntent.FLAG_IMMUTABLE));
        // Never mix the Android allow list and deny list. A missing package aborts the start.
        if(s.policy==1){
            for(String pkg:s.apps)b.addAllowedApplication(pkg);
        }else{
            b.addDisallowedApplication(service.getPackageName());
            if(s.policy==2)for(String pkg:s.apps)b.addDisallowedApplication(pkg);
        }
        tunnel=b.establish();
        if(tunnel==null)throw new IOException("VPN permission unavailable");
        // libXray v26.12.22 duplicates the descriptor and keeps the original owned by us.
        return TunnelConfig.build(profile,address.getHostAddress(),tunnel.getFd(),s.mtu,s.dns,s.fragment);
    }
    boolean running(){
        if(!started||(!proxy&&(tunnel==null||!tunnel.getFileDescriptor().valid())))return false;
        try{
            JSONObject data=invoke("getXrayState",null);
            return data!=null && data.optBoolean("running",false);
        }catch(Exception|LinkageError failure){return false;}
    }
    @Override public void close(){
        boolean failed=false;
        try{
            if(started)invoke("stopXray",null);
        }catch(Exception|LinkageError e){failed=true;}
        finally{
            started=false;
            if(active==this)active=null;
            if(tunnel!=null)try{tunnel.close();}catch(IOException e){failed=true;}
            tunnel=null;address=null;
        }
        if(failed)throw new IllegalStateException("Failed to confirm VPN shutdown");
    }
    int latencyMs(){
        if(!started||address==null)return -1;
        return measure(proxy?null:service,address,port,udp);
    }
    static int probe(Profile profile){
        try{
            InetAddress ip=NetworkAccess.resolve(profile.host);
            if(Thread.currentThread().isInterrupted()||active!=null)return -1;
            return measure(null,ip,profile.port,"hysteria2".equals(profile.protocol));
        }catch(Exception ignored){return -1;}
    }
    private static int measure(VpnService service,InetAddress address,int port,boolean udp){
        if(udp)return echo(service,address);
        // TCP handshake time to the actual numeric server endpoint. No HTTP traffic.
        try(Socket client=new Socket()){
            if(service!=null&&!service.protect(client))return -1;
            long time=SystemClock.elapsedRealtimeNanos();
            client.connect(new InetSocketAddress(address,port),2000);
            return elapsed(time);
        }catch(Exception failure){return -1;}
    }
    private static int elapsed(long time){
        return (int)Math.max(1,(SystemClock.elapsedRealtimeNanos()-time+999_999L)/1_000_000L);
    }
    // UDP-only servers may have no TCP port. Request a normal unprivileged ping
    // socket. If the device or the server disallows echo, no value is displayed.
    private static int echo(VpnService service,InetAddress address){
        FileDescriptor socket=null;
        try{
            boolean v6=address instanceof Inet6Address;
            socket=Os.socket(v6?OsConstants.AF_INET6:OsConstants.AF_INET,OsConstants.SOCK_DGRAM,
                    v6?OsConstants.IPPROTO_ICMPV6:OsConstants.IPPROTO_ICMP);
            if(service!=null)try(ParcelFileDescriptor dup=ParcelFileDescriptor.dup(socket)){
                if(!service.protect(dup.getFd()))return -1;
            }
            Os.setsockoptTimeval(socket,OsConstants.SOL_SOCKET,OsConstants.SO_RCVTIMEO,StructTimeval.fromMillis(2000));
            Os.connect(socket,address,0);
            byte[] request={(byte)(v6?128:8),0,0,0,0,0,0,1};
            byte[] answer=new byte[128];
            long time=SystemClock.elapsedRealtimeNanos();
            if(Os.write(socket,request,0,request.length)!=request.length)return -1;
            int n=Os.read(socket,answer,0,answer.length);
            if(n<8 || (answer[0]&255)!=(v6?129:0) || answer[1]!=0 || answer[6]!=0 || answer[7]!=1)return -1;
            return elapsed(time);
        }catch(Exception|LinkageError failure){return -1;}
        finally{if(socket!=null)try{Os.close(socket);}catch(Exception ignored){}}
    }
}
