package app.j0vpn;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetAddress;
import java.net.Inet4Address;
import java.net.Inet6Address;
import java.net.Proxy;
import java.net.Socket;
import java.net.URI;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.Locale;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLSocketFactory;

/** Resolve once before establishing the tunnel. Reject local and special-use destinations. */
final class NetworkAccess {
    private static final int CAP=2_000_000;
    private static IOException invalid(){return new IOException("Invalid public endpoint");}

    static boolean isPublic(InetAddress address){
        if(address==null || address.isAnyLocalAddress() || address.isLoopbackAddress() ||
                address.isSiteLocalAddress() || address.isLinkLocalAddress() || address.isMulticastAddress())return false;
        byte[] b=address.getAddress();
        int a=b[0]&255, x=b[1]&255, y=b[2]&255;
        if(address instanceof Inet6Address){
            return ((Inet6Address)address).getScopeId()==0 && (a&224)==32 &&
                !(a==32 && (x==2 || (x==1 && (y<2 || (y==13 && (b[3]&255)==184))))) &&
                !(a==63 && x==255 && y<16);
        }
        return address instanceof Inet4Address &&
            !(a==0 || a==10 || a==127 || a>=224 || (a==100 && x>=64 && x<=127) ||
              (a==169 && x==254) || (a==172 && x>=16 && x<=31) ||
              (a==192 && (x==168 || (x==0 && (y==0 || y==2)) || (x==88 && y==99))) ||
              (a==198 && (x==18 || x==19 || (x==51 && y==100))) || (a==203 && x==0 && y==113));
    }
    private static String host(String name) throws Exception {
        if(name==null || name.isEmpty() || name.length()>254 || name.contains("%"))throw invalid();
        String h=name.toLowerCase(Locale.ROOT);
        if(h.startsWith("[")&&h.endsWith("]"))h=h.substring(1,h.length()-1);
        if(h.endsWith("."))h=h.substring(0,h.length()-1);
        if(h.contains(":")||h.matches("[0-9.]+")){
            if(!h.matches("[a-f0-9.:]+")||!isPublic(InetAddress.getByName(h)))throw invalid();
        }else{
            if(!h.matches("[a-z0-9-]+(\\.[a-z0-9-]+)+") ||
                    h.matches(".*\\.(localhost|local|lan|home|internal|arpa|invalid|onion)"))throw invalid();
            for(String label:h.split("\\."))if(label.length()>63||label.startsWith("-")||label.endsWith("-"))throw invalid();
        }
        return h;
    }
    static URI subscriptionUri(String text) throws Exception {
        if(text==null||text.length()>16384||text.matches("(?s).*\\p{Cc}.*"))throw invalid();
        URI uri=new URI(text).parseServerAuthority();
        if(!"https".equalsIgnoreCase(uri.getScheme())||uri.getRawFragment()!=null||
            uri.getRawUserInfo()!=null||uri.getPort()==0||uri.getPort()>65535||uri.getRawAuthority()==null||
            uri.getRawAuthority().endsWith(":"))throw invalid();
        host(uri.getHost());
        return uri;
    }
    static InetAddress resolve(String name) throws Exception {
        final String h=host(name);
        FutureTask<InetAddress[]> task=new FutureTask<>(()->InetAddress.getAllByName(h));
        Thread worker=new Thread(task,"J0Vpn-resolve");
        worker.setDaemon(true);
        worker.start();
        try{
            // Preserve the OS's address sorting (including IPv6-only networks).
            for(InetAddress a:task.get(6,TimeUnit.SECONDS))if(isPublic(a))return a;
            throw invalid();
        }finally{task.cancel(true);}
    }

    // Keep platform trust, hostname verification, SNI and the original HTTPS URL.
    // Re-check the actual connected peer before any TLS or HTTP bytes are sent.
    private static final class PublicTls extends SSLSocketFactory {
        private final SSLSocketFactory delegate;
        PublicTls(SSLSocketFactory platform){delegate=platform;}
        @Override public String[] getDefaultCipherSuites(){return delegate.getDefaultCipherSuites();}
        @Override public String[] getSupportedCipherSuites(){return delegate.getSupportedCipherSuites();}
        @Override public Socket createSocket(Socket s,String host,int port,boolean close) throws IOException {
            if(s==null||!s.isConnected()||!isPublic(s.getInetAddress()))throw invalid();
            return delegate.createSocket(s,host,port,close);
        }
        @Override public Socket createSocket(String host,int port)throws IOException{throw invalid();}
        @Override public Socket createSocket(String host,int port,InetAddress local,int p)throws IOException{throw invalid();}
        @Override public Socket createSocket(InetAddress host,int port)throws IOException{throw invalid();}
        @Override public Socket createSocket(InetAddress host,int port,InetAddress local,int p)throws IOException{throw invalid();}
    }

    static String download(String text) throws Exception {
        URI uri=subscriptionUri(text);
        resolve(uri.getHost());
        HttpsURLConnection request=(HttpsURLConnection)uri.toURL().openConnection(Proxy.NO_PROXY);
        request.setSSLSocketFactory(new PublicTls(request.getSSLSocketFactory()));
        request.setInstanceFollowRedirects(false);
        request.setUseCaches(false);
        request.setRequestProperty("User-Agent","J0Vpn/0.3.0 (Android)");
        request.setRequestProperty("Cache-Control","no-store");
        request.setConnectTimeout(8000);
        request.setReadTimeout(8000);
        long deadline=System.nanoTime()+TimeUnit.SECONDS.toNanos(18);
        try{
            if(request.getResponseCode()!=200 || request.getContentLengthLong()>CAP)throw invalid();
            try(InputStream s=request.getInputStream()){
                return read(s,deadline);
            }
        }finally{request.disconnect();}
    }
    private static final class Payload extends ByteArrayOutputStream {
        void clear(){Arrays.fill(buf,(byte)0);}
        String decode() throws Exception{
            return StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(buf,0,count)).toString();
        }
    }
    static String read(InputStream input,long deadline) throws Exception {
        byte[] buf=new byte[16384];
        Payload data=new Payload();
        try{
            for(int n;(n=input.read(buf))!=-1;){
                if(System.nanoTime()-deadline>=0||n>CAP-data.size())throw invalid();
                data.write(buf,0,n);
            }
            return data.decode();
        }finally{data.clear();Arrays.fill(buf,(byte)0);}
    }
}
