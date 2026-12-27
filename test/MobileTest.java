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
        test(!s.proxy&&!s.advanced&&s.policy==0&&s.apps.isEmpty());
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
    private static void selection() throws Exception {
        for(boolean proxyMode:new boolean[]{false,true}){
            Settings s=new Settings();s.proxy=proxyMode;
            TunnelConfig.validateSelection(s);
            test(s.proxy==proxyMode&&s.policy==0&&s.apps.isEmpty());
            for(int policy=1;policy<=2;policy++){
                s.policy=policy;s.apps.clear();
                reject(()->TunnelConfig.validateSelection(s));
                s.apps.add("org.example.client");
                TunnelConfig.validateSelection(s);
                test(s.proxy==proxyMode&&s.policy==policy&&s.apps.contains("org.example.client"));
            }
        }
        Settings invalid=new Settings();
        for(int policy:new int[]{-1,3}){
            invalid.policy=policy;
            reject(()->TunnelConfig.validateSelection(invalid));
        }
        invalid.policy=0;
        for(int i=0;i<101;i++)invalid.apps.add("org.example.app"+i);
        reject(()->TunnelConfig.validateSelection(invalid));
        reject(()->TunnelConfig.validateSelection(null));
    }
    private static void quick() throws Exception {
        Settings s=new Settings();
        test(s.quickMode==QuickConnect.BEST_ALL&&s.quickServer.isEmpty()&&s.quickServers.isEmpty());
        String one="trojan://not-real@one.example.org:443?security=tls#One";
        String two="trojan://not-real@two.example.org:444?security=tls#Two";
        String three="hy2://synthetic@three.example.org:443#Three";
        s.importText(one+"\n"+two+"\n"+three);
        String first=QuickConnect.id(s.profiles.get(0)),second=QuickConnect.id(s.profiles.get(1)),third=QuickConnect.id(s.profiles.get(2));
        test(QuickConnect.validId(first)&&!first.equals(second));
        s.quickMode=QuickConnect.SPECIFIC;s.quickServer=second;
        s.quickServers.add(first);s.quickServers.add(third);
        Settings restored=Settings.decode(s.encode());
        test(restored.quickMode==QuickConnect.SPECIFIC&&restored.quickServer.equals(second)&&restored.quickServers.size()==2);
        test(QuickConnect.candidates(restored).equals(java.util.Arrays.asList(1)));
        restored.quickMode=QuickConnect.BEST_SELECTED;
        test(QuickConnect.candidates(restored).equals(java.util.Arrays.asList(0,2)));
        java.util.Map<Integer,Integer> latency=new java.util.HashMap<>();latency.put(0,30);latency.put(2,10);
        test(QuickConnect.best(restored,latency)==2);
        latency.put(0,10);restored.selected=0;
        test(QuickConnect.best(restored,latency)==0);
        restored.selected=2;
        test(QuickConnect.best(restored,latency)==2);
        latency.put(0,-1);latency.put(2,-1);
        test(QuickConnect.best(restored,latency)==-1);
        restored.quickMode=QuickConnect.BEST_ALL;
        test(QuickConnect.candidates(restored).size()==3);
        restored.quickMode=QuickConnect.SPECIFIC;restored.quickServer=QuickConnect.id(new Profile("hy2://synthetic@gone.example.org:443#Gone"));
        test(QuickConnect.candidates(restored).isEmpty());
        JSONObject legacy=new JSONObject(restored.encode());legacy.remove("quickMode");legacy.remove("quickServer");legacy.remove("quickServers");
        Settings upgraded=Settings.decode(legacy.toString());
        test(upgraded.quickMode==QuickConnect.BEST_ALL&&upgraded.quickServer.isEmpty()&&upgraded.quickServers.isEmpty());
        restored.quickMode=3;
        reject(()->restored.encode());restored.quickMode=QuickConnect.SPECIFIC;
        restored.quickServer="unsafe";
        reject(()->restored.encode());restored.quickServer=second;
        restored.quickServers.add("bad");
        reject(()->restored.encode());restored.quickServers.remove("bad");
        JSONObject duplicate=new JSONObject(restored.encode());
        duplicate.put("quickServers",new JSONArray().put(first).put(first));
        reject(()->Settings.decode(duplicate.toString()));
        restored.clear();test(restored.quickMode==QuickConnect.BEST_ALL&&restored.quickServer.isEmpty()&&restored.quickServers.isEmpty());
    }
    private static void pingNotice() {
        test(PingNotice.completed(0)==PingNotice.RESULT&&PingNotice.completed(73)==PingNotice.RESULT);
        test(PingNotice.completed(-1)==PingNotice.ERROR);
        test(PingNotice.body(true,false,PingNotice.MEASURING,-1).equals("Measuring ping…"));
        test(PingNotice.body(false,false,PingNotice.MEASURING,-1).equals("Измерение пинга…"));
        test(PingNotice.body(true,false,PingNotice.RESULT,42).equals("Ping · TCP 42 ms"));
        test(PingNotice.body(false,true,PingNotice.RESULT,42).equals("Пинг · ICMP 42 мс"));
        test(PingNotice.body(true,false,PingNotice.ERROR,-1).equals("Ping failed · timeout or server unavailable"));
        test(PingNotice.body(false,false,PingNotice.ERROR,-1).equals("Ошибка пинга · таймаут или сервер недоступен"));
        test(PingNotice.body(true,false,PingNotice.NO_SERVER,-1).equals("Ping unavailable · no current server"));
        test(PingNotice.body(false,false,PingNotice.NO_SERVER,-1).equals("Пинг недоступен · нет текущего сервера"));
        test(PingNotice.body(true,false,PingNotice.NONE,-1)==null);
        test(PingNotice.body(true,false,99,42)==null);
        test(PingNotice.DISPLAY_MS>=5000&&PingNotice.DISPLAY_MS<=15000);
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
        for(int dns=0;dns<3;dns++)for(int mtu:new int[]{1280,1400,1500})for(int fragment=0;fragment<3;fragment++){
            JSONObject plan=new JSONObject(TunnelConfig.proxy(p,"192.0.2.1",456,mtu,dns,fragment,password));
            test(plan.getJSONObject("env").getString("xray.tun.fd").equals("456"));
            test(plan.getJSONObject("log").getString("loglevel").equals("none"));
            JSONArray in=plan.getJSONArray("inbounds"),out=plan.getJSONArray("outbounds");
            test(in.length()==2&&out.length()==2);
            JSONObject tun=in.getJSONObject(0),listener=in.getJSONObject(1);
            test(tun.getString("tag").equals("mobile")&&tun.getString("protocol").equals("tun")
                    &&tun.getJSONObject("settings").getInt("mtu")==mtu);
            test(out.getJSONObject(0).getString("tag").equals("proxy")
                    &&out.getJSONObject(0).getString("protocol").equals("trojan")
                    &&out.getJSONObject(1).getString("protocol").equals("dns"));
            test(out.getJSONObject(0).getJSONObject("streamSettings").has("finalmask")== (fragment!=0));
            test(listener.getString("listen").equals("127.0.0.1")&&listener.getInt("port")==10888
                    &&listener.getString("protocol").equals("socks"));
            JSONObject settings=listener.getJSONObject("settings");
            test(settings.getString("auth").equals("password")&&!settings.getBoolean("udp")
                    &&settings.getString("ip").equals("127.0.0.1"));
            JSONArray users=settings.getJSONArray("accounts");
            test(users.length()==1&&users.getJSONObject(0).getString("user").equals("j0vp")
                    &&users.getJSONObject(0).getString("pass").equals(password));
            test(plan.getJSONObject("dns").getJSONArray("servers").getString(0)
                    .equals("https://"+TunnelConfig.resolver(dns)+"/dns-query")
                    &&plan.getJSONObject("dns").getBoolean("disableFallback"));
            JSONObject routing=plan.getJSONObject("routing");
            JSONArray rules=routing.getJSONArray("rules");
            JSONObject dnsRule=rules.getJSONObject(0);
            test(routing.getString("domainStrategy").equals("AsIs")&&rules.length()==1
                    &&dnsRule.getJSONArray("inboundTag").getString(0).equals("mobile")
                    &&dnsRule.getString("port").equals("53")&&dnsRule.getString("outboundTag").equals("dns-out"));
            test(!plan.toString().contains("freedom")&&!plan.toString().contains("https+local"));
        }
        for(String bad:new String[]{null,"","weak",password+"!"})
            reject(()->TunnelConfig.proxy(p,"192.0.2.1",456,1400,1,0,bad));
        reject(()->TunnelConfig.proxy(p,"192.0.2.1",-1,1400,1,0,password));
        reject(()->TunnelConfig.proxy(p,"192.0.2.1",456,1234,1,0,password));
        reject(()->TunnelConfig.proxy(p,"192.0.2.1",456,1400,3,0,password));
    }
    public static void main(String[] args) throws Exception {
        network(); settings(); selection(); quick(); pingNotice(); tunnel(); proxy();
        System.out.println("PASS "+checks+" mobile settings, app policies, public addresses, TUN and proxy checks (offline)");
    }
}
