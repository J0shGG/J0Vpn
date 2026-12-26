package app.j0vpn;

import java.nio.charset.StandardCharsets;
import java.util.Base64;
import java.util.List;
import org.json.JSONObject;

/** JVM tests. All fixtures are local, synthetic and non-routable. No Android context required. */
final class ProfileTest {
    private static final String IP = "127.0.0.1";
    private static final String UUID = "12121212-1212-4212-8212-121212121212";
    private static final String VLESS = "vless://"+UUID+"@node.example.org:443?";
    private static final String LINK = VLESS+"security=tls&type=ws&path=%2Fa%3Fx%3D1%2B2&host=edge.example.org#Москва";
    private static final String TROJAN = "trojan://synthetic%40pass%3Akey+1@node.example.org:443?";
    private static final String HY2 = "hy2://user:synthetic@node.example.org?sni=edge.example.org&insecure=0";
    private static final String PBK = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA";
    private static final String REALITY = VLESS+"security=reality&sni=localhost&sid=0123&pbk="+PBK;
    private static final String SS = "ss://"+base64("aes-256-gcm:synthetic:@pass")+"@node.example.org:8443";
    private static int assertions;

    private static String base64(String s) {
        return Base64.getUrlEncoder().withoutPadding().encodeToString(s.getBytes(StandardCharsets.UTF_8));
    }
    private static void check(boolean ok,String name) {
        if (!ok) throw new AssertionError(name);
        assertions++;
    }
    private static void reject(String text) throws Exception {
        try {
            Profile.parse(text,new int[1]);
            throw new AssertionError("Invalid input accepted");
        } catch (IllegalArgumentException expected) {
            check(expected.getCause()==null && !expected.toString().contains("synthetic") &&
                !expected.toString().contains("://") && !expected.toString().contains(UUID),"Error exposed credentials");
        }
    }
    private static void rejectFragment(Profile profile,int mode) throws Exception {
        try {
            profile.outbound(IP,mode);
            throw new AssertionError("Incompatible fragmentation accepted");
        } catch (IllegalArgumentException expected) {
            check(!expected.toString().contains("synthetic"),"Outbound error exposed credentials");
        }
    }
    private static void subscriptions() throws Exception {
        String body="\ufeff"+String.join("\r\n",LINK,TROJAN,SS,HY2,SS,"trojan://bad","bad://example","ignored");
        for (String text:new String[]{body,base64(body),Base64.getMimeEncoder().encodeToString(body.getBytes(StandardCharsets.UTF_8))}) {
            int[] skipped={-1};
            List<Profile> profiles=Profile.parse(text,skipped);
            check(profiles.size()==4 && skipped[0]==2,"Deduplication and skip count");
            check(profiles.get(0).name.equals("Москва") && profiles.get(0).link.equals(LINK),"Label and source");
            check(profiles.get(1).protocol.equals("trojan") && profiles.get(2).protocol.equals("shadowsocks")
                && profiles.get(3).protocol.equals("hysteria2"),"Scheme order");
        }
        check(Profile.parse(LINK,null).size()==1,"Optional skipped counter");
        check(new Profile("hy2://demo@[2001:db8::1]").host.equals("2001:db8::1"),"IPv6 literal");
        check(new Profile("trojan://demo@пример.рф:443").host.equals("xn--e1afmkfd.xn--p1ai"),"IDN host");
        check(new Profile(LINK.replace("Москва","New York")).name.equals("New York"),"Spaces in label");
        for (String text:new String[]{LINK.replace("Москва",UUID),REALITY+"#"+PBK,TROJAN+"#password=synthetic",
               SS+"#synthetic%3A%40pass",HY2+"#synthetic",LINK.replace("Москва","vless%253A%252F%252Fabc")})
            check(new Profile(text).name.equals("node.example.org"),"Credential in profile label");
        check(!new Profile(LINK).toString().contains(UUID),"Credential in toString");
    }
    private static void outbound() throws Exception {
        Profile v=new Profile(LINK);
        JSONObject out=v.outbound(IP,0);
        JSONObject first=out.getJSONObject("settings");
        check(!first.has("vnext")&&!first.has("users"),"Flat VLESS settings required by Xray");
        check(first.getString("address").equals(IP) && first.getInt("port")==443,"Pinned endpoint");
        check(first.getString("id").equals(UUID),"VLESS identity");
        JSONObject stream=out.getJSONObject("streamSettings");
        check(stream.getJSONObject("tlsSettings").getString("serverName").equals(v.host),"SNI preserved");
        check(stream.getJSONObject("wsSettings").getString("path").equals("/a?x=1+2"),"Escaped path");
        check(new Profile(VLESS+"type=raw&security=tls").transport.equals("tcp"),"TCP alias");
        check(new Profile(VLESS+"type=splithttp&security=tls").transport.equals("xhttp"),"XHTTP alias");
        Profile reality=new Profile(REALITY+"&flow=xtls-rprx-vision");
        JSONObject real=reality.outbound(IP,2).getJSONObject("streamSettings").getJSONObject("realitySettings");
        check(real.getString("publicKey").equals(PBK) && real.getString("shortId").equals("0123"),"REALITY data");
        JSONObject trojan=new Profile(TROJAN+"peer=edge.example.org&alpn=h2%2Chttp%2F1.1").outbound(IP,0);
        check(trojan.getJSONObject("settings").getString("password").equals("synthetic@pass:key+1"),"Trojan encoding");
        JSONObject tls=trojan.getJSONObject("streamSettings").getJSONObject("tlsSettings");
        check(tls.getJSONArray("alpn").length()==2 && tls.getString("serverName").equals("edge.example.org"),"ALPN and peer");
        Profile ss=new Profile(SS);
        check(ss.port==8443 && ss.security.equals("aead") &&
            ss.outbound(IP,0).getJSONObject("settings").getString("password").equals("synthetic:@pass"),"SIP002");
        String key=Base64.getEncoder().encodeToString(new byte[16]).replace("=","%3D");
        Profile newer=new Profile("ss://2022-blake3-aes-128-gcm:"+key+"@node.example.org:443");
        check(newer.security.equals("aead-2022") && !newer.canFragment(),"AEAD-2022");
        Profile hy=new Profile(HY2);
        JSONObject quic=hy.outbound(IP,0);
        check(hy.port==443 && hy.transport.equals("quic") && quic.getString("protocol").equals("hysteria"),"Hysteria2 default");
        check(quic.getJSONObject("streamSettings").getJSONObject("hysteriaSettings").getString("auth").equals("user:synthetic"),"Hysteria2 auth");
        check(new Profile("hysteria2://demo@node.example.org:8443/").port==8443,"Hysteria2 alias");
    }
    private static void fragments() throws Exception {
        for (String prefix:new String[]{VLESS,TROJAN}) for (String type:new String[]{"tcp","ws","httpupgrade","grpc","xhttp"}) {
            Profile p=new Profile(prefix+"security=tls&type="+type+"&serviceName=local");
            check(p.canFragment(),"Compatible transport");
            for (int i=0;i<3;i++) {
                JSONObject out=p.outbound(IP,i);
                check(out.getString("protocol").equals(p.protocol) && !out.has("routing"),"Unexpected outbound");
                JSONObject stream=out.getJSONObject("streamSettings");
                check(stream.has("finalmask")== (i>0),"Fragmentation state");
                if (i==0) continue;
                JSONObject config=stream.getJSONObject("finalmask").getJSONArray("tcp").getJSONObject(0).getJSONObject("settings");
                check(config.getString("packets").equals("tlshello") && config.getString("maxSplit").equals(i==1?"2":"4")
                    && config.getJSONArray("lengths").getString(0).equals(i==1?"128":"64")
                    && config.getJSONArray("delays").getString(0).equals("0"),"Bounded ClientHello settings");
            }
        }
        for (String link:new String[]{SS,HY2,REALITY+"&type=grpc",VLESS+"security=tls&alpn=h3",
                VLESS+"security=tls&type=xhttp&mode=packet-up",VLESS+"security=tls&type=ws&flow=xtls-rprx-vision"}) {
            Profile p=new Profile(link);
            check(!p.canFragment(),"Unsupported mode accepted");
            rejectFragment(p,1);
        }
        rejectFragment(new Profile(LINK),-1);
        rejectFragment(new Profile(LINK),3);
    }
    private static void invalidInputs() throws Exception {
        for (String text:new String[]{"","not base64","/w==","https://invalid.example/path","vless://synthetic@host:0?security=tls",
             VLESS+"security=none", VLESS+"security=tls&SeCurity=tls", VLESS+"security=tls&allowInsecure=true",
             VLESS+"security=tls&pinSHA256=123",VLESS+"security=tls&path=%0D%0A",VLESS+"security=tls&host=%FF",
             VLESS+"security=reality&pbk=short&sni=localhost",REALITY.replace("0123","123"),
             TROJAN+"security=none",TROJAN+"peer=a.example&sni=b.example",TROJAN+"unknown=abc",
             "trojan://synthetic%0Apass@host:443","trojan://synthetic@host:65536","trojan://synthetic@host:443/path",
             "hy2://synthetic@host:0",HY2+"&obfs=demo",HY2.replace("insecure=0","insecure=1"),
             "ss://none:synthetic@host:443","ss://aes-128-cfb:synthetic@host:443",
             "ss://2022-blake3-aes-128-gcm:MQ%3D%3D@host:443",SS+"?plugin=unsupported"})
            reject(text);
        StringBuilder rows=new StringBuilder();
        for (int i=0;i<=500;i++) rows.append(LINK).append(i).append('\n');
        reject(rows.toString());
        StringBuilder huge=new StringBuilder(LINK);
        while(huge.length()<60001)huge.append("\n\n\n\n\n\n\n\n\n\n");
        huge.append(LINK);
        reject(huge.toString());
        reject(LINK+"\n"+new String(new char[1_000_001]).replace('\0','Я'));
    }
    public static void main(String[] args) throws Exception {
        subscriptions(); outbound(); fragments(); invalidInputs();
        System.out.println("PASS "+assertions+" profile checks (offline)");
    }
}
