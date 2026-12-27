package app.j0vpn;

import java.io.ByteArrayInputStream;
import java.net.InetAddress;
import java.nio.charset.StandardCharsets;
import org.json.JSONObject;
import org.json.JSONArray;

/** Offline. No network resolution of names, system stores, VPN or app enumeration. */
public final class MobileTest {
    private static int checks;
    private static void test(boolean ok){
        if(!ok)throw new AssertionError("Mobile check failed at "+checks);
        checks++;
    }
    private interface Operation {void run() throws Exception;}
    private static void reject(Operation op) throws Exception {
        try{op.run();}catch(Exception expected){checks++;return;}
        throw new AssertionError("Expected rejection at "+checks);
    }
    private static void network() throws Exception {
        for(String ip:new String[]{"0.0.0.0","10.1.1.1","127.0.0.1","172.16.0.9","192.168.1.1","192.0.2.1",
                "100.72.1.1","169.254.169.254","198.18.1.1","203.0.113.5","255.255.255.255","::1","fc00::1","fe80::1",
                "2001:db8::1","2002::1","::ffff:127.0.0.1"})test(!NetworkAccess.isPublic(InetAddress.getByName(ip)));
        for(String ip:new String[]{"1.1.1.1","8.8.8.8","2606:4700:4700::1111"})test(NetworkAccess.isPublic(InetAddress.getByName(ip)));
        for(String url:new String[]{"http://example.org/a","https://127.0.0.1/x","https://localhost/a","https://[::1]/a",
                "https://[fc00::22]/x","https://secret@example.org/x","https://example.org:0/x",
                "https://example.org:65536/x","https://example.org/a#token","https://host.local/a","file:///tmp/x",
                "https://example.org/a\nhttps://other.example.org/b","https://10.0.0.5/","https://singlehost/"}){
            reject(()->NetworkAccess.subscriptionUri(url));
        }
        test(NetworkAccess.subscriptionUri("https://example.org/list?key=synthetic").getHost().equals("example.org"));
        test(NetworkAccess.read(new ByteArrayInputStream("привет".getBytes(StandardCharsets.UTF_8)),System.nanoTime()+5_000_000_000L).equals("привет"));
        reject(()->NetworkAccess.read(new ByteArrayInputStream(new byte[]{(byte)0xce,0x24}),System.nanoTime()+5_000_000_000L));
        reject(()->NetworkAccess.read(new ByteArrayInputStream(new byte[2_000_001]),System.nanoTime()+5_000_000_000L));
        reject(()->NetworkAccess.read(new ByteArrayInputStream(new byte[]{1}),System.nanoTime()-1));
    }
    private static void settings() throws Exception {
        Settings s=new Settings();
        test(!s.proxy&&!s.advanced);
        test(!s.readyForBoot());
        String link="trojan://not-real@node.example.org:443?security=tls#profile";
        String sub="https://sub.example.org/demo";
        String manual="hy2://synthetic@other.example.org:443#manual";
        s.importText(manual);
        test(s.readyForBoot());
        s.proxy=true;s.advanced=true;
        Settings proxy=Settings.decode(s.encode());
        test(proxy.proxy&&proxy.advanced&&!proxy.readyForBoot());
        JSONObject legacy=new JSONObject(s.encode());
        legacy.remove("proxy");legacy.remove("advanced");
        Settings upgraded=Settings.decode(legacy.toString());
        test(!upgraded.proxy&&!upgraded.advanced&&upgraded.readyForBoot());
        s.proxy=false;s.advanced=false;
        s.policy=1;
        test(!s.readyForBoot());
        s.policy=2;
        test(!s.readyForBoot());
        s.policy=0;s.fragment=1;
        test(!s.readyForBoot());
        s.fragment=0;
        test(s.profiles.size()==1&&s.subscription.isEmpty());
        s.merge(link,sub,false);
        test(s.profiles.size()==2&&s.selected==0&&s.subscription.equals(sub));
        s.english=true;s.policy=1;s.apps.add("org.example.client");
        s.dns=2;s.fragment=1;s.mtu=1280;
        s.merge(link.replace("not-real@","rotated@"),sub,true);
        test(s.selectedProfile().link.contains("rotated")&&s.profiles.size()==2);
        String snapshot=s.encode();
        reject(()->s.merge("",sub,true));
        test(snapshot.equals(s.encode()));
        Settings restored=Settings.decode(snapshot);
        test(restored.readyForBoot());
        test(restored.english&&restored.policy==1&&restored.apps.equals(s.apps)&&restored.dns==2&&restored.mtu==1280&&restored.fragment==1);
        restored.removeSubscription();
        test(restored.profiles.size()==1&&restored.selectedProfile().link.equals(manual)&&restored.fragment==0&&restored.subscription.isEmpty());
        restored.removeSelected();
        test(!restored.readyForBoot());
        test(restored.selectedProfile()==null);
        for(String key:new String[]{"selected","policy","fragment","dns","version","mtu","remote"})
            reject(()->Settings.decode(new JSONObject(snapshot).put(key,600).toString()));
        for(String name:new String[]{"app.j0vpn","com.example..demo","com.example;other","", "unsafe/path"})
            reject(()->Settings.decode(new JSONObject(snapshot).put("apps",new JSONArray().put(name)).toString()));
        s.removeSelected();s.clear();test(s.profiles.isEmpty()&&s.selectedProfile()==null&&s.subscription.isEmpty());
    }
    private static void tunnel() throws Exception {
        Profile p=new Profile("trojan://not-real@node.example.org:443?security=tls#Offline");
        for(int dns=0;dns<3;dns++)for(int mtu:new int[]{1280,1400,1500})for(int fragment=0;fragment<3;fragment++){
            String config=TunnelConfig.build(p,"192.0.2.1",123,mtu,dns,fragment);
            JSONObject plan=new JSONObject(config);
            test(plan.getJSONObject("env").getString("xray.tun.fd").equals("123"));
            test(plan.getJSONArray("inbounds").length()==1 && plan.getJSONArray("inbounds").getJSONObject(0)
                    .getString("protocol").equals("tun"));
            test(plan.getJSONArray("inbounds").getJSONObject(0).getJSONObject("settings").getInt("mtu")==mtu);
            JSONArray out=plan.getJSONArray("outbounds");
            test(out.length()==2&&out.getJSONObject(0).getString("protocol").equals("trojan")
                    &&out.getJSONObject(1).getString("protocol").equals("dns"));
            test(!config.contains("freedom")&&!config.contains("https+local")&&plan.getJSONObject("dns").getBoolean("disableFallback"));
            test(plan.getJSONObject("dns").getJSONArray("servers").getString(0).equals("https://"+TunnelConfig.resolver(dns)+"/dns-query"));
            test(out.getJSONObject(0).getJSONObject("streamSettings").has("finalmask")== (fragment!=0));
            JSONObject request=new JSONObject(TunnelConfig.request("runXray",config));
            test(request.getInt("apiVersion")==3&&request.getJSONObject("payload").getString("xrayJson").equals(config));
        }
        reject(()->TunnelConfig.build(p,"192.0.2.1",-1,1280,1,1));
        reject(()->TunnelConfig.build(p,"192.0.2.1",3,1234,1,1));
        reject(()->TunnelConfig.build(p,"192.0.2.1",3,1280,3,1));
        reject(()->TunnelConfig.response("{\"success\":false,\"error\":\"internal\"}"));
        test(TunnelConfig.response("{\"success\":true,\"data\":{\"running\":true}}").getBoolean("running"));
    }
    private static void proxy() throws Exception {
        Profile p=new Profile("trojan://not-real@node.example.org:443?security=tls#Offline");
        String password="abcdefghijklmnopqrstuv_-";
        for(int fragment=0;fragment<3;fragment++){
            JSONObject plan=new JSONObject(TunnelConfig.proxy(p,"192.0.2.1",fragment,password));
            test(!plan.has("env")&&!plan.has("dns")&&!plan.has("routing"));
            test(plan.getJSONObject("log").getString("loglevel").equals("none"));
            JSONArray in=plan.getJSONArray("inbounds"),out=plan.getJSONArray("outbounds");
            test(in.length()==1&&out.length()==1&&out.getJSONObject(0).getString("protocol").equals("trojan"));
            test(out.getJSONObject(0).getJSONObject("streamSettings").has("finalmask")== (fragment!=0));
            JSONObject listener=in.getJSONObject(0);
            test(listener.getString("listen").equals("127.0.0.1")&&listener.getInt("port")==10888
                    &&listener.getString("protocol").equals("socks"));
            JSONObject settings=listener.getJSONObject("settings");
            test(settings.getString("auth").equals("password")&&!settings.getBoolean("udp"));
            JSONArray users=settings.getJSONArray("accounts");
            test(users.length()==1&&users.getJSONObject(0).getString("user").equals("j0vp")
                    &&users.getJSONObject(0).getString("pass").equals(password));
        }
        for(String bad:new String[]{null,"","weak",password+"!"})
            reject(()->TunnelConfig.proxy(p,"192.0.2.1",0,bad));
    }
    public static void main(String[] args) throws Exception {
        network(); settings(); tunnel(); proxy();
        System.out.println("PASS "+checks+" mobile settings, public addresses, TUN and proxy checks (offline)");
    }
}
