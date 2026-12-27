package app.j0vpn;

import org.json.JSONArray;
import org.json.JSONObject;

/** Native TUN with DNS over HTTPS or an authenticated loopback proxy. */
final class TunnelConfig {
    private static final String[] RESOLVERS={"1.1.1.1","9.9.9.9","8.8.8.8"};
    static String resolver(int index){
        if(index<0||index>=RESOLVERS.length)throw new IllegalArgumentException();
        return RESOLVERS[index];
    }
    private static JSONObject obj(Object... pairs) throws Exception {
        JSONObject item=new JSONObject();
        for(int i=0;i<pairs.length;i+=2)item.put((String)pairs[i],pairs[i+1]);
        return item;
    }
    private static JSONArray arr(Object... values) throws Exception {
        JSONArray array=new JSONArray();
        for(Object value:values)array.put(value);
        return array;
    }
    static String proxy(Profile profile,String ip,int fragment,String password) throws Exception {
        if(password==null||!password.matches("[A-Za-z0-9_-]{24}"))throw new IllegalArgumentException();
        // Xray's SOCKS listener also accepts HTTP with the same account.
        JSONObject account=obj("user","j0vp","pass",password);
        JSONObject settings=obj("auth","password","accounts",arr(account),"udp",false,"ip","127.0.0.1");
        JSONObject inbound=obj("listen","127.0.0.1","port",10888,"protocol","socks","settings",settings);
        return obj("log",obj("loglevel","none"),"inbounds",arr(inbound),
                "outbounds",arr(profile.outbound(ip,fragment))).toString();
    }
    static String build(Profile profile,String ip,int fd,int mtu,int dns,int fragment) throws Exception {
        if(fd<0 || (mtu!=1280 && mtu!=1400 && mtu!=1500))throw new IllegalArgumentException();
        JSONObject proxy=profile.outbound(ip,fragment).put("tag","proxy");
        JSONObject tun=obj("tag","mobile","protocol","tun","settings",obj("name","J0Vpn","mtu",mtu));
        JSONObject dnsOut=obj("tag","dns-out","protocol","dns","settings",new JSONObject());
        JSONObject dnsRule=obj("type","field","inboundTag",arr("mobile"),"port","53","outboundTag","dns-out");
        JSONObject dnsConfig=obj("servers",arr("https://"+resolver(dns)+"/dns-query"),
                "disableFallback",true,"tag","via-vpn");
        return obj("log",obj("loglevel","none"),
                "env",obj("xray.tun.fd",Integer.toString(fd)),
                "inbounds",arr(tun),"outbounds",arr(proxy,dnsOut),
                "dns",dnsConfig,"routing",obj("domainStrategy","AsIs","rules",arr(dnsRule))).toString();
    }
    static String request(String method,String config) throws Exception {
        JSONObject payload=new JSONObject();
        if(config!=null)payload.put("xrayJson",config);
        return obj("apiVersion",3,"method",method,"payload",payload).toString();
    }
    static JSONObject response(String value) throws Exception {
        JSONObject envelope=new JSONObject(value);
        if(!envelope.getBoolean("success"))throw new IllegalStateException("VPN core rejected operation");
        return envelope.optJSONObject("data");
    }
}
