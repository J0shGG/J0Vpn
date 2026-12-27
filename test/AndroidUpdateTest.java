package app.j0vpn;

import java.io.ByteArrayInputStream;
import java.nio.charset.StandardCharsets;
import org.json.JSONArray;
import org.json.JSONObject;

/** Offline tests for Android UID transfer rates and release-list validation. */
public final class AndroidUpdateTest {
    private static int checks;
    private static void test(boolean ok){
        if(!ok)throw new AssertionError("Android update/transfer check failed at "+checks);
        checks++;
    }
    private interface Operation {void run() throws Exception;}
    private static void reject(Operation op) throws Exception {
        try{op.run();}catch(Exception expected){checks++;return;}
        throw new AssertionError("Expected rejection at "+checks);
    }
    private static void rates() throws Exception {
        TransferStats.Meter meter=new TransferStats.Meter();
        test(meter.sample(1000,2000,1000)[0]==0);
        long[] speed=meter.sample(5000,10000,2000);
        test(speed[0]==4000 && speed[1]==8000);
        test(meter.sample(6000,11000,2500)[0]==2000);
        test(meter.sample(10,20,3000)[0]==0);
        test(meter.sample(1000,2000,3000)[1]==0);
        test(meter.sample(2000,3000,2000)[0]==0);
        test(meter.sample(-1,3000,4000)[0]==0);
        meter.reset();
        test(meter.sample(9_000_000,10_000_000,1000)[0]==0);
        test(TransferStats.rate(0,true).equals("0 B/s"));
        test(TransferStats.rate(999,true).equals("999 B/s"));
        test(!TransferStats.rate(1000,true).equals("1,0 KB/s"));
        test(TransferStats.rate(1000,true).equals("1.0 KB/s"));
        test(TransferStats.rate(12000,true).equals("12 KB/s"));
        test(TransferStats.rate(1_500_000,false).equals("1,5 МБ/с"));
        test(TransferStats.label(1000,2000,false).equals("RX ↓ 1,0 КБ/с  ·  TX ↑ 2,0 КБ/с"));
        test(UpdateChecker.read(new ByteArrayInputStream("ok".getBytes(StandardCharsets.UTF_8)),System.nanoTime()+5_000_000_000L).equals("ok"));
        reject(()->UpdateChecker.read(new ByteArrayInputStream(new byte[1_048_577]),System.nanoTime()+5_000_000_000L));
        reject(()->UpdateChecker.read(new ByteArrayInputStream(new byte[]{1}),System.nanoTime()-1));
    }
    private static JSONObject entry(String tag) throws Exception {
        return new JSONObject().put("tag_name",tag).put("draft",false).put("prerelease",false)
                .put("html_url","https://invalid.example/apk");
    }
    private static void updates() throws Exception {
        test(UpdateChecker.ENDPOINT.equals("https://api.github.com/repos/J0shGG/J0Vpn/releases?per_page=10"));
        test(UpdateChecker.compare("0.3.7","0.3.6")>0);
        test(UpdateChecker.compare("0.4.0","0.3.99")>0);
        test(UpdateChecker.compare("1.0.0","0.99.99")>0);
        test(UpdateChecker.compare("0.3.6","0.3.6")==0);
        test(UpdateChecker.compare("0.3.5","0.3.6")<0);
        for(String bad:new String[]{null,"","0.3","v0.3.7","00.3.7","0.03.7","0.3.07","0.3.7-beta","0.3.7.1","2147483648.0.0"})
            reject(()->UpdateChecker.compare(bad,"0.3.6"));

        String single=new JSONArray().put(entry("android-v0.3.7")).toString();
        UpdateChecker.Release release=UpdateChecker.parse(single,"0.3.6");
        test(release!=null && release.version.equals("0.3.7") && release.tag.equals("android-v0.3.7"));
        test(release.page.equals("https://github.com/J0shGG/J0Vpn/releases/tag/android-v0.3.7"));
        test(UpdateChecker.parse(single,"0.3.7")==null);
        test(UpdateChecker.parse(single,"0.3.8")==null);

        JSONArray mixed=new JSONArray()
                .put(entry("windows-v9.9.9"))
                .put(entry("android-v0.3.7"))
                .put(entry("android-v0.3.8"))
                .put(entry("android-v0.4.0"))
                .put(entry("android-v0.3.6"))
                .put(entry("android-v0.4.0-beta"))
                .put(entry("unrelated-v8.0.0"));
        mixed.getJSONObject(3).put("draft",false);
        release=UpdateChecker.parse(mixed.toString(),"0.3.6");
        test(release!=null && release.version.equals("0.4.0") && release.tag.equals("android-v0.4.0"));
        test(release.page.equals("https://github.com/J0shGG/J0Vpn/releases/tag/android-v0.4.0"));
        test(UpdateChecker.parse(mixed.toString(),"0.4.0")==null);

        JSONArray ignored=new JSONArray().put(entry("windows-v9.9.9"))
                .put(entry("android-v0.5.0").put("draft",true))
                .put(entry("android-v0.6.0").put("prerelease",true))
                .put(entry("android-v0.7.0-beta"))
                .put(entry("android-v0.8.07"))
                .put(entry("android-v2147483648.0.0"));
        test(UpdateChecker.parse(ignored.toString(),"0.3.6")==null);
        test(UpdateChecker.parse(new JSONArray().put(entry("windows-v0.3.7")).put(entry("android-v0.3.7")).toString(),"0.3.6").version.equals("0.3.7"));
        reject(()->UpdateChecker.parse("{\"tag_name\":\"android-v0.3.7\"}","0.3.6"));
        reject(()->UpdateChecker.parse(new JSONArray().put(new JSONObject()).toString(),"0.3.6"));
        JSONArray tooMany=new JSONArray();
        for(int i=0;i<11;i++)tooMany.put(entry("windows-v"+i+".0.0"));
        reject(()->UpdateChecker.parse(tooMany.toString(),"0.3.6"));
        reject(()->UpdateChecker.parse(single,"0.3"));
    }
    public static void main(String[] args) throws Exception {
        rates();updates();
        System.out.println("PASS "+checks+" Android update-list and UID transfer-rate checks (offline)");
    }
}
