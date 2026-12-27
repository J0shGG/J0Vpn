package app.j0vpn;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.Proxy;
import java.net.URL;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.HttpsURLConnection;
import org.json.JSONArray;
import org.json.JSONObject;

/** One bounded, platform-TLS GitHub release-list check. No APK handling. */
final class UpdateChecker {
    static final String ENDPOINT="https://api.github.com/repos/J0shGG/J0Vpn/releases?per_page=10";
    private static final String RELEASE_PAGE="https://github.com/J0shGG/J0Vpn/releases/tag/";
    private static final int CAP=1_048_576;

    static final class Release {
        final String version,tag,page;
        Release(String version,String tag){
            this.version=version;this.tag=tag;this.page=RELEASE_PAGE+tag;
        }
    }

    private static int[] version(String value){
        if(value==null || value.length()>64 || !value.matches("(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)"))
            throw new IllegalArgumentException("Invalid semantic version");
        String[] parts=value.split("\\.",-1);
        int[] result=new int[3];
        for(int i=0;i<3;i++){
            long part;
            try{part=Long.parseLong(parts[i]);}catch(NumberFormatException invalid){throw new IllegalArgumentException("Invalid semantic version");}
            if(part>Integer.MAX_VALUE)throw new IllegalArgumentException("Invalid semantic version");
            result[i]=(int)part;
        }
        return result;
    }

    static int compare(String left,String right){
        int[] a=version(left),b=version(right);
        for(int i=0;i<3;i++)if(a[i]!=b[i])return Integer.compare(a[i],b[i]);
        return 0;
    }

    private static String androidVersion(String tag){
        if(tag.length()>73 || !tag.matches("android-v(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)"))return null;
        String value=tag.substring("android-v".length());
        try{version(value);}catch(IllegalArgumentException invalid){return null;}
        return value;
    }

    static Release parse(String json,String current) throws Exception {
        version(current);
        JSONArray releases=new JSONArray(json);
        if(releases.length()>10)throw new IOException("Unexpected release count");
        Release newest=null;
        for(int i=0;i<releases.length();i++){
            JSONObject candidate=releases.getJSONObject(i);
            if(candidate.optBoolean("draft") || candidate.optBoolean("prerelease"))continue;
            String tag=candidate.getString("tag_name"),version=androidVersion(tag);
            if(version==null || compare(version,current)<=0)continue;
            if(newest==null || compare(version,newest.version)>0)newest=new Release(version,tag);
        }
        return newest;
    }

    static Release fetch(String current) throws Exception {
        HttpsURLConnection request=(HttpsURLConnection)new URL(ENDPOINT).openConnection(Proxy.NO_PROXY);
        request.setInstanceFollowRedirects(false);
        request.setUseCaches(false);
        request.setConnectTimeout(6000);
        request.setReadTimeout(6000);
        request.setRequestProperty("Accept","application/vnd.github+json");
        request.setRequestProperty("X-GitHub-Api-Version","2022-11-28");
        request.setRequestProperty("User-Agent","J0Vpn-Android");
        request.setRequestProperty("Cache-Control","no-store");
        long deadline=System.nanoTime()+TimeUnit.SECONDS.toNanos(12);
        try{
            if(request.getResponseCode()!=200 || request.getContentLengthLong()>CAP)throw new IOException("Release check failed");
            try(InputStream input=request.getInputStream()){
                return parse(read(input,deadline),current);
            }
        }finally{request.disconnect();}
    }

    static String read(InputStream input,long deadline) throws Exception {
        ByteArrayOutputStream data=new ByteArrayOutputStream();
        byte[] buffer=new byte[8192];
        for(int n;(n=input.read(buffer))!=-1;){
            if(System.nanoTime()-deadline>=0 || n>CAP-data.size())throw new IOException("Oversized release response");
            data.write(buffer,0,n);
        }
        return StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(data.toByteArray())).toString();
    }
}
