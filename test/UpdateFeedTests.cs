using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Security.Cryptography;
using System.Text;
using J0Vpn;

// All requests are constructed but never sent. Tests use an ephemeral signing key.
static class UpdateFeedTests {
    static int checks;
    static void Check(bool ok,string detail){
        if(!ok)throw new Exception(detail);
        checks++;
    }
    static byte[] Ascii(string text){return Encoding.ASCII.GetBytes(text);}
    static byte[] Sign(RSACryptoServiceProvider rsa,string line){
        return Ascii(line+"\r\n"+Convert.ToBase64String(rsa.SignData(Ascii(line),"SHA256"))+"\r\n");
    }
    static void ManifestTests(){
        var current=new Version(0,3,5,0);
        byte[] file=Ascii("test");
        const string hash="9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08";
        const string header="J0Vpn-Windows-x64 0.3.6 4 "+hash;
        using(var rsa=new RSACryptoServiceProvider(2048,new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
            string key=rsa.ToXmlString(false);
            byte[] manifest=Sign(rsa,header);
            bool up;
            var update=UpdateFeed.Parse(manifest,current,key,out up);
            Check(!up && update!=null && update.Size==4 && update.Version==new Version(0,3,6,0),"Signed release");
            Check(update.Matches(file) && !update.Matches(Ascii("Test")) && !update.Matches(Ascii("test!")),"Size and digest");
            Check(!UpdateFeed.Verify(file,manifest,current),"Test key must not pass production validation");
            string lf=Encoding.ASCII.GetString(manifest).Replace("\r","").TrimEnd();
            Check(UpdateFeed.Parse(Ascii(lf),current,key,out up)!=null,"LF manifest");
            foreach(var version in new[]{new Version(0,3,6),new Version(0,3,6,0),new Version(1,0,0,0)})
                Check(UpdateFeed.Parse(manifest,version,key,out up)==null && up,"No replay or downgrade");
            foreach(string line in new[]{header.Replace("0.3.6","0.3.6.1"),header.Replace("0.3.6","0.03.6"),
                header.Replace(" 4 "," 0 "),header.Replace(" 4 "," 104857601 "),header.Replace("x64","arm64"),
                header+" https://example.invalid",header.Substring(0,header.Length-1)})
                Check(UpdateFeed.Parse(Sign(rsa,line),current,key,out up)==null && !up,"Reject malformed signed release");
            foreach(byte[] wrong in new[]{null,new byte[4097],Ascii("Not Found"),Ascii(lf+"\nextra"),
                Ascii(lf.Replace("0.3.6","0.3.5")),Ascii(lf.Replace(" 4 "," 9 ")),Ascii(lf.Replace(hash,new string('0',64))),
                Ascii(lf.TrimEnd('=')),Ascii(header+"\nAAAA")})
                Check(UpdateFeed.Parse(wrong,current,key,out up)==null && !up,"Bad signature or unavailable feed");
        }
    }
    static void NetworkTests(){
        foreach(bool exe in new[]{false,true}){
            var raw=UpdateFeed.Request(exe);
            string name=exe?"J0Vpn.exe":"update.txt";
            Check(raw.RequestUri.AbsoluteUri=="https://raw.githubusercontent.com/J0shGG/J0Vpn/main/"+name &&
                raw.Headers[HttpRequestHeader.Authorization]==null,"Public endpoint");
            Check(!raw.AllowAutoRedirect && !raw.UseDefaultCredentials && raw.Proxy==null &&
                    raw.CachePolicy.Level==RequestCacheLevel.NoCacheNoStore && raw.Timeout>0 && raw.ReadWriteTimeout>0,
                    "No redirects, cache or default credentials");
        }

        Check(UpdateFeed.Read(new MemoryStream(Ascii("123")),4,true)==null,"Short response");
        Check(UpdateFeed.Read(new MemoryStream(Ascii("12345")),4,false)==null,"Oversize response");
        Check(UpdateFeed.Read(new MemoryStream(Ascii("123")),4,false).Length==3,"Short manifest");
        Check(UpdateFeed.Read(new MemoryStream(Ascii("1234")),4,true).Length==4,"Exact response");
    }
    public static void Main(string[] args){
        ManifestTests();NetworkTests();
        if(args.Length==2){
            byte[] file=File.ReadAllBytes(args[0]),manifest=File.ReadAllBytes(args[1]);
            Check(UpdateFeed.Verify(file,manifest,new Version(0,0,0,0)),"Signed release EXE");
            var version=new Version(FileVersionInfo.GetVersionInfo(args[0]).FileVersion);
            Check(Encoding.ASCII.GetString(manifest).StartsWith("J0Vpn-Windows-x64 "+version.ToString(3)+" ",StringComparison.Ordinal) &&
                !UpdateFeed.Verify(file,manifest,version),"Manifest agrees with actual file version");
        }
        Console.WriteLine("PASS  "+checks+" signed update and HTTP policy checks (offline)");
    }
}
