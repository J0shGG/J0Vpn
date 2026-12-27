package app.j0vpn;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;

/** Stable, non-secret profile references and deterministic quick-connect selection. */
final class QuickConnect {
    static final int BEST_ALL=0,SPECIFIC=1,BEST_SELECTED=2;

    static String id(Profile profile){
        try{
            byte[] digest=MessageDigest.getInstance("SHA-256").digest(profile.link.getBytes(StandardCharsets.UTF_8));
            return Base64.getUrlEncoder().withoutPadding().encodeToString(digest);
        }catch(java.security.NoSuchAlgorithmException impossible){throw new AssertionError(impossible);}
    }
    static boolean validId(String value){
        return value!=null && value.matches("[A-Za-z0-9_-]{43}");
    }
    static int indexOfLink(Settings settings,String link){
        for(int i=0;i<settings.profiles.size();i++)if(settings.profiles.get(i).link.equals(link))return i;
        return -1;
    }
    static int specificIndex(Settings settings){
        if(settings.quickServer.isEmpty())return -1;
        for(int i=0;i<settings.profiles.size();i++)if(id(settings.profiles.get(i)).equals(settings.quickServer))return i;
        return -1;
    }
    static List<Integer> candidates(Settings settings){
        List<Integer> result=new ArrayList<>();
        if(settings==null)return result;
        if(settings.quickMode==SPECIFIC){
            int index=specificIndex(settings);if(index>=0)result.add(index);
            return result;
        }
        for(int i=0;i<settings.profiles.size();i++){
            if(settings.quickMode==BEST_ALL || settings.quickServers.contains(id(settings.profiles.get(i))))result.add(i);
        }
        return result;
    }
    static int best(Settings settings,Map<Integer,Integer> latency){
        int best=-1,bestMs=Integer.MAX_VALUE;
        for(int index:candidates(settings)){
            Integer value=latency.get(index);
            if(value==null || value<0)continue;
            if(best<0 || value<bestMs || (value==bestMs && index==settings.selected)){
                best=index;bestMs=value;
            }
        }
        return best;
    }
}
