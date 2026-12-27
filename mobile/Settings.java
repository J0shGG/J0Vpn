package app.j0vpn;

import android.content.Context;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import org.json.JSONArray;
import org.json.JSONObject;

/** One authenticated snapshot. A subscription occupies a prefix of the list. */
final class Settings {
    boolean english = !"ru".equals(Locale.getDefault().getLanguage());
    boolean advanced,proxy;
    int policy, dns, mtu=1400, fragment, selected, quickMode;
    final List<Profile> profiles=new ArrayList<>();
    final Set<String> apps=new LinkedHashSet<>();
    final Set<String> quickServers=new LinkedHashSet<>();
    String quickServer="",subscription="";
    private int remote;

    static synchronized Settings load(Context c) throws Exception {
        byte[] data=ProfileVault.read(c);
        if(data==null)return new Settings();
        try{return decode(new String(data,StandardCharsets.UTF_8));}
        finally{java.util.Arrays.fill(data,(byte)0);}
    }
    void save(Context c) throws Exception {
        synchronized(Settings.class) {
            byte[] data=encode().getBytes(StandardCharsets.UTF_8);
            try{ProfileVault.write(c,data);}
            finally{java.util.Arrays.fill(data,(byte)0);}
        }
    }
    private static void require(boolean valid){
        if(!valid)throw new IllegalArgumentException("Invalid settings");
    }
    private static void checkSize(List<Profile> list){
        require(list.size()<=500);
        int total=0;
        for(Profile profile:list){
            total+=profile.link.getBytes(StandardCharsets.UTF_8).length;
            require(total<=2_000_000);
        }
    }
    private void validate() throws Exception {
        checkSize(profiles);
        require(remote>=0 && remote<=profiles.size());
        require(selected>=0 && selected<Math.max(1,profiles.size()));
        require(policy>=0 && policy<=2 && dns>=0 && dns<=2 && fragment>=0 && fragment<=2);
        require(quickMode>=QuickConnect.BEST_ALL && quickMode<=QuickConnect.BEST_SELECTED);
        require(quickServer.isEmpty() || QuickConnect.validId(quickServer));
        require(quickServers.size()<=500);
        for(String id:quickServers)require(QuickConnect.validId(id));
        require(mtu==1280 || mtu==1400 || mtu==1500);
        require(apps.size()<=100);
        for(String app:apps)
            require(app!=null&&app.length()<=255&&!app.equals("app.j0vpn")&&app.matches("[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z][A-Za-z0-9_]*)*"));
        if(!subscription.isEmpty())NetworkAccess.subscriptionUri(subscription);
        else require(remote==0);
    }
    String encode() throws Exception {
        validate();
        JSONArray links=new JSONArray(), packages=new JSONArray(), quick=new JSONArray();
        for(Profile p:profiles)links.put(p.link);
        for(String app:apps)packages.put(app);
        for(String id:quickServers)quick.put(id);
        return new JSONObject().put("version",1).put("english",english).put("policy",policy)
                .put("advanced",advanced).put("proxy",proxy)
                .put("dns",dns).put("mtu",mtu).put("fragment",fragment).put("selected",selected)
                .put("quickMode",quickMode).put("quickServer",quickServer).put("quickServers",quick)
                .put("subscription",subscription).put("remote",remote)
                .put("links",links).put("apps",packages).toString();
    }
    static Settings decode(String data) throws Exception {
        JSONObject o=new JSONObject(data);
        require(o.getInt("version")==1);
        Settings s=new Settings();
        s.english=o.getBoolean("english");
        s.advanced=o.optBoolean("advanced",false); s.proxy=o.optBoolean("proxy",false);
        s.policy=o.getInt("policy"); s.dns=o.getInt("dns"); s.mtu=o.getInt("mtu");
        s.fragment=o.getInt("fragment"); s.selected=o.getInt("selected");
        s.quickMode=o.optInt("quickMode",QuickConnect.BEST_ALL);
        s.quickServer=o.optString("quickServer","");
        s.subscription=o.getString("subscription"); s.remote=o.getInt("remote");
        JSONArray links=o.getJSONArray("links"), apps=o.getJSONArray("apps"), quick=o.optJSONArray("quickServers");
        require(links.length()<=500 && apps.length()<=100 && (quick==null || quick.length()<=500));
        for(int i=0;i<links.length();i++)s.profiles.add(new Profile(links.getString(i)));
        for(int i=0;i<apps.length();i++)require(s.apps.add(apps.getString(i)));
        if(quick!=null)for(int i=0;i<quick.length();i++)require(s.quickServers.add(quick.getString(i)));
        s.validate();
        return s;
    }
    Profile selectedProfile(){
        return selected>=0&&selected<profiles.size()?profiles.get(selected):null;
    }
    boolean readyForBoot(){
        Profile p=selectedProfile();
        return !proxy && p!=null && (policy==0 || !apps.isEmpty()) && (fragment==0 || p.canFragment());
    }
    int importText(String input) throws Exception {
        require(input!=null && input.length()<=2_000_000);
        String text=input.trim();
        boolean online=text.regionMatches(true,0,"https://",0,8);
        return merge(online?NetworkAccess.download(text):text,online?text:"",false);
    }
    int refresh() throws Exception {
        require(!subscription.isEmpty());
        return merge(NetworkAccess.download(subscription),subscription,true);
    }
    int merge(String data,String url,boolean updating) throws Exception {
        boolean online=!url.isEmpty();
        if(online)NetworkAccess.subscriptionUri(url);
        int[] skipped={0};
        List<Profile> incoming=Profile.parse(data,skipped);
        require(!incoming.isEmpty());
        Profile target=updating&&selectedProfile()!=null?selectedProfile():incoming.get(0);
        List<Profile> manual=new ArrayList<>(profiles.subList(remote,profiles.size()));
        Set<String> unique=new LinkedHashSet<>();
        for(Profile p:manual)unique.add(p.link);
        if(!online)for(Profile p:incoming)if(unique.add(p.link))manual.add(p);
        List<Profile> result=new ArrayList<>();
        for(Profile p:online?incoming:profiles.subList(0,remote))if(unique.add(p.link))result.add(p);
        int numberRemote=result.size();
        result.addAll(manual);
        checkSize(result);
        int index=0, fallback=-1;
        for(int i=0;i<result.size();i++){
            Profile p=result.get(i);
            if(p.link.equals(target.link)){index=i;fallback=-1;break;}
            if(fallback<0 && p.protocol.equals(target.protocol)&&p.host.equals(target.host)
                    && p.port==target.port && p.name.equals(target.name))fallback=i;
        }
        profiles.clear(); profiles.addAll(result);
        remote=numberRemote;
        if(online)subscription=url;
        selected=fallback<0?index:fallback;
        resetFragmentIfNeeded();
        return skipped[0];
    }
    void removeSelected(){
        if(selectedProfile()==null)return;
        if(selected<remote)remote--;
        profiles.remove(selected);
        selected=Math.max(0,Math.min(selected,profiles.size()-1));
        resetFragmentIfNeeded();
    }
    void removeSubscription(){
        profiles.subList(0,remote).clear();
        selected=Math.max(0,selected-remote);
        remote=0; subscription="";
        resetFragmentIfNeeded();
    }
    void clear(){
        selected=remote=fragment=quickMode=0;
        quickServer="";quickServers.clear();
        subscription="";profiles.clear();
    }
    private void resetFragmentIfNeeded(){
        if(selectedProfile()==null||!selectedProfile().canFragment())fragment=0;
    }
}
