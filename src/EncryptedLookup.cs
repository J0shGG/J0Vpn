using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Cache;
using System.Net.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace J0Vpn {
// Optional pre-tunnel resolver. It accepts a DNS name only, never a subscription URL, token or port.
// HTTPS connects to a fixed address and validates the certificate for the resolver's DNS name.
static class EncryptedLookup {
    const int MaxBody=65536;
    public sealed class Record {
        public string name {get;set;}
        public int type {get;set;}
        public string data {get;set;}
    }
    public sealed class AnswerSet {
        public int? Status {get;set;}
        public bool TC {get;set;}
        public bool CD {get;set;}
        public Record[] Question {get;set;}
        public Record[] Answer {get;set;}
    }
    static string Canonical(string name){
        if(name==null || name.Length>254)return "";
        if(name.EndsWith(".",StringComparison.Ordinal))name=name.Substring(0,name.Length-1);
        return name.ToLowerInvariant();
    }
    public static bool IsDomain(string name) {
        string domain=Canonical(name);
        if(domain.Length==0||domain.Length>253||domain.IndexOf('.')<1)return false;
        string[] labels=domain.Split('.');
        return labels.All(x=>x.Length<=63&&Regex.IsMatch(x,@"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z"))
            && !new[]{"local","internal","localhost","lan","home","arpa","onion","invalid"}.Contains(labels.Last());
    }
    static Notice Failure(){
        return new Notice("Не удалось получить публичный IP через HTTPS. Выберите другой DNS в настройках сети.","Could not resolve a public address over HTTPS. Select another DNS provider in Network settings.");
    }
    // Accept only addresses belonging to the exact question, following a bounded CNAME chain.
    public static IPAddress[] ReadAnswers(string host,int type,string json){
        if(json==null||json.Length>MaxBody||!IsDomain(host)||(type!=1&&type!=28))throw Failure();
        AnswerSet data;
        try{data=new JavaScriptSerializer {MaxJsonLength=MaxBody,RecursionLimit=10}.Deserialize<AnswerSet>(json);}
        catch(InvalidOperationException){throw Failure();}
        catch(ArgumentException){throw Failure();}
        catch(FormatException){throw Failure();}
        catch(OverflowException){throw Failure();}
        if(data==null||data.Status!=0||data.TC||data.CD||data.Question==null||data.Question.Length!=1||
           data.Question[0]==null||data.Question[0].type!=type||Canonical(data.Question[0].name)!=Canonical(host))throw Failure();
        if(data.Answer==null)return new IPAddress[0];
        if(data.Answer.Length>128||data.Answer.Any(r=>r==null))throw Failure();
        string owner=Canonical(host);
        var visited=new HashSet<string>();
        var addresses=new List<IPAddress>();
        for(int hops=0;hops<12;hops++){
            if(!visited.Add(owner))throw Failure();
            string alias=null;
            foreach(var r in data.Answer.Where(x=>Canonical(x.name)==owner)){
                if(r.type==5){
                    if(alias!=null || !IsDomain(r.data))throw Failure();
                    alias=Canonical(r.data);
                }else if(r.type==type){
                    IPAddress ip;
                    if(String.IsNullOrEmpty(r.data)||!IPAddress.TryParse(r.data,out ip))throw Failure();
                    if((type==1)!=(ip.AddressFamily==AddressFamily.InterNetwork))throw Failure();
                    if(NetworkTarget.IsPublic(ip))addresses.Add(ip);
                }
            }
            if(alias==null)return addresses.Distinct().ToArray();
            if(addresses.Count!=0)throw Failure();
            owner=alias;
        }
        throw Failure();
    }
    public static HttpWebRequest MakeRequest(string name,int type,int provider){
        if((provider!=1&&provider!=2)||!IsDomain(name)||(type!=1&&type!=28))throw Failure();
        bool cloudflare=provider==1;
        string endpoint=cloudflare?"https://1.1.1.1/dns-query":"https://8.8.8.8/resolve";
        string query="?name="+Uri.EscapeDataString(Canonical(name))+"&type="+(type==1?"A":"AAAA");
        if(!cloudflare)query+="&edns_client_subnet=0.0.0.0%2F0";
        var request=(HttpWebRequest)WebRequest.Create(endpoint+query);
        request.Host=cloudflare?"cloudflare-dns.com":"dns.google";
        request.Proxy=null;
        request.AllowAutoRedirect=false;
        request.Accept="application/dns-json";
        request.ConnectionGroupName=Guid.NewGuid().ToString("N");
        request.KeepAlive=false;
        request.ReadWriteTimeout=4500;
        request.Timeout=5000;
        request.MaximumResponseHeadersLength=16;
        request.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
        request.ServerCertificateValidationCallback=(s,c,chain,errors)=>errors==SslPolicyErrors.None;
        return request;
    }
    static IPAddress[] Query(string host,int type,int provider){
        var request=MakeRequest(host,type,provider);
        try{
            using(var cancel=new Timer(o=>request.Abort(),null,6500,Timeout.Infinite))
            using(var response=(HttpWebResponse)request.GetResponse()){
                if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>MaxBody)throw Failure();
                using(var data=new MemoryStream())using(var stream=response.GetResponseStream()){
                    byte[] buffer=new byte[4096];int read;
                    while((read=stream.Read(buffer,0,buffer.Length))>0){
                        if(data.Length+read>MaxBody)throw Failure();
                        data.Write(buffer,0,read);
                    }
                    return ReadAnswers(host,type,Encoding.UTF8.GetString(data.ToArray()));
                }
            }
        }catch(WebException e){if(e.Response!=null)e.Response.Close();throw Failure();}
        catch(IOException){throw Failure();}
    }
    public static IPAddress[] Resolve(string host,int family,int provider){
        if(family<0||family>3)throw Failure();
        int type=(family==1||family==3)?28:1;
        var addresses=Query(host,type,provider);
        if(addresses.Length==0 && family<2)addresses=Query(host,type==1?28:1,provider);
        if(addresses.Length==0)throw Failure();
        return addresses;
    }
}
}
