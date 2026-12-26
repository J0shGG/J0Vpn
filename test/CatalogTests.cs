using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Net.Security;

namespace J0Vpn {
static partial class Tests {
    static void CatalogScenarios(){
        Test("Old profile migration and invalid entry recovery",delegate{
            var legacy=Codec.Read<Preferences>("{\"Links\":[],\"Mode\":2}");
            Check(legacy.Mtu==1400&&legacy.Lookup==0&&legacy.SubscribedCount==-1,"Unexpected defaults");
            legacy.Subscription="https://example.org/one";
            legacy.Links=new[]{"invalid",Link};
            legacy.Selected=1;
            int skipped;
            var list=Catalog.Restore(legacy,out skipped);
            Check(skipped==1&&list.Single().Link==Link&&legacy.Selected==0&&Catalog.RemoteCount(legacy)==1,"Migration");
        });
        Test("Manual links survive subscription refresh, rotation and removal",delegate{
            var settings=new Preferences();
            const string sub="https://example.org/one";
            var one=new Server(Link);var two=new Server("trojan://synthetic@alt.example.org:443#Local");
            var newer=new Server(Link.Replace("12121212-","13131313-"));
            var list=Catalog.Import(settings,new List<Server>(),new List<Server>{one},sub,false);
            Check(Catalog.RemoteCount(settings)==1,"Remote count");
            list=Catalog.Import(settings,list,new List<Server>{two,two},"",false);
            Check(list.Count==2&&list[settings.Selected].Link==two.Link&&settings.Subscription==sub,"Manual add");
            list=Catalog.Import(settings,list,new List<Server>{newer,two},sub,true);
            Check(list.Count==2&&list[settings.Selected].Link==two.Link&&Catalog.RemoteCount(settings)==1,"Manual refresh");
            settings.Selected=0;
            list=Catalog.Import(settings,list,new List<Server>{one},sub,true);
            Check(list[settings.Selected].Link==one.Link,"Credential rotation");
            list=Catalog.Delete(settings,list,true,false);
            Check(list.Single().Link==two.Link&&settings.Subscription=="","Remove only remote");
            list=Catalog.Delete(settings,list,false,true);
            Check(list.Count==0&&settings.Links.Length==0,"Remove all");
        });
        Test("Manual duplicate is not lost and oversize merge is atomic",delegate{
            var settings=new Preferences();
            var sub="https://example.org/sub";
            var server=new Server(Link);
            var prior=Catalog.Import(settings,new List<Server>(),new List<Server>{server},sub,false);
            var manual=Catalog.Import(settings,prior,new List<Server>{server},"",false);
            Check(manual.Count==1&&Catalog.RemoteCount(settings)==0,"Duplicates");
            var tooMany=Enumerable.Range(1,500).Select(i=>new Server(Prefix+"security=tls#Item"+i)).ToList();
            Reject(delegate{Catalog.Import(settings,manual,tooMany,sub,true);});
            Check(settings.Links.Single()==Link&&manual.Count==1,"Oversized merge changed active settings");
        });
        Test("Encrypted DNS builds pinned HTTPS-only requests without credentials",delegate{
            foreach(int provider in new[]{1,2})foreach(int type in new[]{1,28}){
                var r=EncryptedLookup.MakeRequest("NODE.example.org.",type,provider);
                Check(r.RequestUri.Scheme=="https"&&r.RequestUri.Host==(provider==1?"1.1.1.1":"8.8.8.8"),"Resolver IP");
                Check(r.Proxy==null&&!r.AllowAutoRedirect&&r.Credentials==null&&r.CachePolicy.Level==RequestCacheLevel.NoCacheNoStore,"HTTP policy");
                Check(r.Host==(provider==1?"cloudflare-dns.com":"dns.google"),"TLS authority");
                Check(r.RequestUri.Query.Contains("name=node.example.org&")&&r.RequestUri.Query.Contains(type==1?"type=A":"type=AAAA"),"Question");
                Check(!r.ServerCertificateValidationCallback(null,null,null,SslPolicyErrors.RemoteCertificateNameMismatch),"Name mismatch");
                Check(!r.ServerCertificateValidationCallback(null,null,null,SslPolicyErrors.RemoteCertificateChainErrors),"Invalid certificate chain");
            }
            foreach(string host in new[]{"localhost","localhost.local","bad\r\nname.domain","example.org/token","name.example.org?secret=1","name..local","-x.example.org"}){
                Reject(delegate{EncryptedLookup.MakeRequest(host,1,1);});
            }
            Check(NetworkTarget.Resolve("1.1.1.1",2,1).Equals(IPAddress.Parse("1.1.1.1")),"Numeric hosts must bypass name lookup");
        });
        Test("Encrypted DNS validates questions, aliases, record types and public addresses",delegate{
            const string host="node.example.org";
            string reply=Codec.Write(new {Status=0,TC=false,CD=false,Question=new[]{new {name=host+".",type=1}},
                Answer=new[]{new {name=host,type=5,data="edge.example.org."},
                    new {name="edge.example.org.",type=1,data="127.0.0.1"},
                    new {name="not-requested.example.org.",type=1,data="9.9.9.9"},
                    new {name="EDGE.example.org",type=1,data="1.1.1.1"}}});
            Check(EncryptedLookup.ReadAnswers(host,1,reply).Single().Equals(IPAddress.Parse("1.1.1.1")),"Alias address");
            Reject(delegate{EncryptedLookup.ReadAnswers("different.example.org",1,reply);});
            Reject(delegate{EncryptedLookup.ReadAnswers(host,28,reply);});
            foreach(var bad in new[]{reply.Replace("\"TC\":false","\"TC\":true"),reply.Replace("\"Status\":0","\"Status\":2"),
                reply.Replace("edge.example.org.","node.example.org."),"{}",new string('x',65537)})
                Reject(delegate{EncryptedLookup.ReadAnswers(host,1,bad);});
            string v6=Codec.Write(new {Status=0,Question=new[]{new {name=host,type=28}},Answer=new[]{new {name=host,type=28,data="2606:4700:4700::1111"}}});
            Check(EncryptedLookup.ReadAnswers(host,28,v6).Length==1,"AAAA record");
        });
    }
}
}
