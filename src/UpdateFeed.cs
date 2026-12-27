using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace J0Vpn {
// Call Check and Download on a worker thread. Neither method writes to disk.
internal sealed class UpdateFeed {
    const string PublicKey="<RSAKeyValue><Modulus>4ASh84DVXi6posjGlUgOgOdTE+8jSutEXn1RC3YZOseAX3fjVb3zbhdhyeoj4EBj2JsTtIrtxp8j2+TDYjhrW06000IHs9ZgkLWFpGbgxf7miaD8lhYnbDSzSMOaxohS2BHes2zDVgiq4dPzBKqB5LINHlM1j4UVI/Q95Dlqd7K+Z4u3Bj5hgE6rcDlms2QNExHmkNIttkVkDgulsZjNdPEh8dCt8rOR8rfpw06kpEd0vqvq6mm3RHTLajSQre5ATO7zAdz01cXhsFUENA9bqvZr6mvamEFLNe5pj1dUo2xltLuG++7Gb0kjIh/WlLUJcPrzNrBjmUwiXcwyRyNcX5ZoMxZKnMI2b8PgfgUvF+W7dqgUSXmLfu+OWojtSPf8xUWNeLTMdvqOZ9RaMorp16Hs/SlPfiyBtfwXbKT4BsjlDC2wF9b4fFw/KF7Z0xhaDRDw7UFTRiCElU8291c0KU+/9GKH0E9g7iRD3g6U04sBjc/QH/0WQropxDPWTp5l</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    const int ManifestLimit=4096,FileLimit=100*1024*1024;
    internal readonly Version Version;
    internal readonly string Sha256;
    internal readonly int Size;
    internal readonly byte[] Manifest;

    UpdateFeed(Version version,int size,string hash,byte[] manifest){
        Version=version;Size=size;Sha256=hash;Manifest=manifest;
    }

    internal static UpdateFeed Check(Version current){
        bool ignored;
        return Check(current,out ignored);
    }
    internal static UpdateFeed Check(Version current,out bool upToDate){
        return Parse(Fetch(false,ManifestLimit),current,PublicKey,out upToDate);
    }
    internal byte[] Download(){
        byte[] file=Fetch(true,Size);
        return Matches(file)?file:null;
    }
    internal static bool Verify(byte[] file,byte[] signedManifest,Version current){
        return VerifyPackage(file,signedManifest,current)!=null;
    }
    internal static UpdateFeed VerifyPackage(byte[] file,byte[] signedManifest,Version current){
        bool ignored;
        var update=Parse(signedManifest,current,PublicKey,out ignored);
        return update!=null && update.Matches(file)?update:null;
    }
    internal bool Matches(byte[] file){
        if(file==null || file.Length!=Size)return false;
        using(var sha=SHA256.Create())
            return String.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-",""),Sha256,StringComparison.OrdinalIgnoreCase);
    }

    // The signature covers the exact first ASCII line, excluding its newline.
    internal static UpdateFeed Parse(byte[] manifest,Version current,string publicKey,out bool upToDate){
        upToDate=false;
        if(manifest==null || manifest.Length>ManifestLimit || current==null)return null;
        var m=Regex.Match(Encoding.ASCII.GetString(manifest),
            @"\A(J0Vpn-Windows-x64 ([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}) ([1-9][0-9]{0,8}) ([A-Fa-f0-9]{64}))\r?\n([A-Za-z0-9+/]+={0,2})(?:\r?\n)?\z");
        if(!m.Success)return null;
        Version v;
        if(!System.Version.TryParse(m.Groups[2].Value,out v) || v.ToString()!=m.Groups[2].Value ||
           v.Major>65534 || v.Minor>65534 || v.Build>65534)return null;
        v=new Version(v.Major,v.Minor,v.Build,0);
        int size=Int32.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture);
        if(size>FileLimit)return null;
        try{
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
                rsa.FromXmlString(publicKey);
                if(rsa.KeySize<2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(m.Groups[1].Value),"SHA256",
                    Convert.FromBase64String(m.Groups[5].Value)))return null;
            }
        }catch(Exception){return null;}
        upToDate=v<=current || (current.Revision<0 && v.ToString(3)==current.ToString());
        return upToDate?null:new UpdateFeed(v,size,m.Groups[4].Value,manifest);
    }

    internal static HttpWebRequest Request(bool executable){
        string name=executable?"J0Vpn.exe":"update.txt";
        var req=(HttpWebRequest)WebRequest.Create("https://raw.githubusercontent.com/J0shGG/J0Vpn/main/"+name);
        req.Proxy=null;
        req.AllowAutoRedirect=false;
        req.KeepAlive=false;
        req.UserAgent="J0Vpn-Windows-Updater";
        req.MaximumResponseHeadersLength=32;
        req.Timeout=req.ReadWriteTimeout=12000;
        req.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
        req.ServerCertificateValidationCallback=(sender,cert,chain,errors)=>errors==SslPolicyErrors.None;
        return req;
    }
    static byte[] Fetch(bool executable,int limit){
        try{
            var req=Request(executable);
            using(var timer=new Timer(_=>req.Abort(),null,executable?180000:15000,Timeout.Infinite))
            using(var response=(HttpWebResponse)req.GetResponse()){
                if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit ||
                    (executable && response.ContentLength>=0 && response.ContentLength!=limit))return null;
                using(var stream=response.GetResponseStream())return Read(stream,limit,executable);
            }
        }catch(WebException e){
            if(e.Response!=null)e.Response.Close();
            return null;
        }catch(Exception){return null;}
    }
    internal static byte[] Read(Stream stream,int limit,bool exact){
        var data=new byte[limit];
        int n,used=0;
        while(used<limit && (n=stream.Read(data,used,limit-used))>0)used+=n;
        if(used<limit){
            if(exact)return null;
            Array.Resize(ref data,used);
        }else if(stream.ReadByte()!=-1)return null;
        return data;
    }
}
}
