using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using J0Vpn;

// Standalone portable tests. No network, filesystem access, UI or real credentials.
public static class ImportSafetyTests {
    const string Key="synthetic-key-019";
    const string Node="node.example.org:443";
    const string Trojan="trojan://"+Key+"@"+Node;
    const string Vless="vless://11111111-1111-4111-8111-111111111111@"+Node+"?security=tls";
    const string Subscription="https://provider.example.org/subscriptions/one";
    static int checks;
    static string Encode(string s){
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+','-').Replace('/','_');
    }
    static void Check(bool success,string error){
        if(!success)throw new Exception(error);
        checks++;
    }
    static void Reject(Action operation){
        try{operation();}
        catch(Notice ex){
            Check(!ex.Message.Contains(Key) && !String.IsNullOrEmpty(ex.English) && !ex.English.Contains(Key),"Credential in error or missing translation");
            return;
        }
        throw new Exception("Invalid input accepted");
    }
    static void Hidden(string uri,string secret){
        var profile=new Server(uri);
        Check(!profile.Name.Contains(secret) && !profile.ToString().Contains(secret),"Sensitive label");
    }
    static void Labels(){
        string encoded=Encode("aes-256-gcm:"+Key);
        Hidden(Trojan+"#Test%20"+Key,Key);
        Hidden("hy2://user:"+Key+"@"+Node+"#"+Key,Key);
        Hidden("ss://"+encoded+"@"+Node+"#"+encoded,encoded);
        Hidden("ss://"+encoded+"@"+Node+"#"+Key,Key);
        Hidden(Vless+"#11111111-1111-4111-8111-111111111111","11111111-1111-4111-8111-111111111111");
        Hidden(Vless+"#"+Uri.EscapeDataString(Trojan),Key);
        Hidden(Vless+"#"+Uri.EscapeDataString("token="+Key),Key);
        Hidden("trojan://other%40token@"+Node+"#other%2540token","other%40token");
        var safe=new Server(Trojan+"#A%E2%80%AE%E2%80%A8B");
        Check(safe.Name=="AB" && safe.Id==Key,"Display control removal");
    }
    static void Parse(){
        int skipped;
        var rows=new[]{Vless,Trojan,"hy2://"+Key+"@"+Node,"ss://aes-128-gcm:"+Key+"@"+Node};
        string mixed=String.Join("\n",rows)+"\n"+Trojan+"\n"+Vless+"&insecure=1";
        foreach(string value in new[]{mixed,Encode(mixed)}){
            var servers=Server.Parse(value,out skipped);
            Check(servers.Select(x=>x.Link).SequenceEqual(rows) && skipped==1,"Mixed subscription");
        }
        foreach(string bad in new[]{
            Vless+"&sNi=one&sni=two",Vless+"&sni=node.example.org%2Fsecret",Vless+"&allow_insecure=true",
            Vless+"&skip-cert-verify=1",Vless+"&pinSHA256=abc",Vless+"&verifyPeerCertByName=node.example.org",
            Vless.Replace("=tls","=reality&sni=node.example.org&pbk=short"),Trojan+"?security=none",
            Trojan+"?allowInsecure=true",Trojan+"?sni=node.example.org%00foo","hy2://"+Key+"@"+Node+"?insecure=1",
            "ss://aes-128-cfb:"+Key+"@"+Node,"ss://aes-256-gcm:"+Key+"@"+Node+"?plugin=x",
            Vless+String.Concat(Enumerable.Range(0,65).Select(i=>"&opt"+i+"=1")),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Trojan+"#").Concat(new byte[]{255}).ToArray()),
            new string(' ',2000001)+Trojan, Trojan+"#"+new string('\u0410',1000001),
            String.Join("\n",Enumerable.Range(0,501).Select(i=>Trojan+"#"+i)),Trojan+new string('\n',10001)+Vless
        })Reject(delegate{int dropped;Server.Parse(bad,out dropped);});
    }
    static void Profiles(){
        int skipped;
        var p=new Preferences{Policy=3,Apps=new List<string>{@"C:\Program Files\Example\app.exe"},Links=new[]{Trojan,Vless},
            Selected=1,Subscription=Subscription,SubscribedCount=1};
        var current=Catalog.Restore(p,out skipped);
        Check(skipped==0 && p.Policy==3 && p.Apps.Count==1 && Catalog.RemoteCount(p)==1,"Policy or origin reset");
        var fresh=new List<Server>{new Server(Trojan+"#new")};
        Reject(delegate{Catalog.Import(p,current,new List<Server>(),Subscription,true);});
        Reject(delegate{Catalog.Import(p,current,fresh,"http://provider.example.org/test",true);});
        Reject(delegate{Catalog.Import(p,current,fresh,"https://"+Key+"@provider.example.org/test",true);});
        Check(p.Subscription==Subscription && p.Links.SequenceEqual(new[]{Trojan,Vless}) && p.Selected==1,"Failed update changed the profile");
        current=Catalog.Import(p,current,fresh,Subscription,true);
        Check(current.Count==2 && current[p.Selected].Link==Vless && Catalog.RemoteCount(p)==1,"Lost manually added server");
        p.Subscription="http://provider.example.org/test";
        p.Apps.Add(null);
        p.Links=Enumerable.Range(0,503).Select(i=>Trojan+"#"+i).ToArray();
        p.Selected=502;
        current=Catalog.Restore(p,out skipped);
        Check(skipped==3 && current.Count==500 && p.Selected==499 && p.Apps.Count==0 && p.Subscription=="","Restored settings outside limits");
        var large=Enumerable.Range(0,300).Select(i=>new Server(Trojan+"#"+new string('\u0410',3900)+i)).ToList();
        Reject(delegate{Catalog.Import(new Preferences(),new List<Server>(),large,Subscription,false);});
        p.Links=large.Select(x=>x.Link).ToArray();
        current=Catalog.Restore(p,out skipped);
        Check(skipped>0 && p.Links.Sum(x=>Encoding.UTF8.GetByteCount(x))<=2000000,"UTF-8 restore limit");
    }
    public static int Main(){
        Labels();Parse();Profiles();
        Console.WriteLine("PASS  "+checks+" import safety checks on CLR "+Environment.Version);
        return 0;
    }
}