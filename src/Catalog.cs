using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace J0Vpn {
// The subscription occupies a prefix. Refresh only replaces that prefix.
// Older preferences contain either a single subscription or manual links.
public static class Catalog {
    static bool ValidSubscription(string url){
        Uri u;
        return !String.IsNullOrWhiteSpace(url) && url.Length<=16384 && !url.Any(char.IsControl)
            && url.StartsWith("https://",StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(url,UriKind.Absolute,out u) && u.Scheme=="https" && !u.IsLoopback
            && u.UserInfo=="" && u.Fragment=="" && u.Port>0;
    }
    static bool ValidApplication(string path){
        return !String.IsNullOrWhiteSpace(path) && path.Length<=1024 && !path.Any(char.IsControl)
            && Regex.IsMatch(path,@"^[A-Za-z]:\\[^<>:""|?*]+\.exe$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    public static int RemoteCount(Preferences p){
        if(String.IsNullOrEmpty(p.Subscription) || p.Links==null)return 0;
        return p.SubscribedCount<0?p.Links.Length:Math.Min(p.SubscribedCount,p.Links.Length);
    }
    public static List<Server> Restore(Preferences p,out int skipped){
        skipped=0;
        if(p.Links==null)p.Links=new string[0];
        if(!ValidSubscription(p.Subscription))p.Subscription="";
        // Never silently apply only part of an invalid allow/block list.
        // An empty selection makes per-application modes wait for a new selection.
        if(p.Apps==null || p.Apps.Count>100 || !p.Apps.All(ValidApplication))p.Apps=new List<string>();
        if(p.Mode<0||p.Mode>3)p.Mode=0;
        if(p.Mode!=0)p.LastProxyMode=p.Mode;
        if(p.LastProxyMode<1||p.LastProxyMode>3)p.LastProxyMode=1;
        if(p.Policy<0||p.Policy>3)p.Policy=0;
        if(p.Stack<0||p.Stack>2)p.Stack=0;
        if(p.Dns<0||p.Dns>2)p.Dns=0;
        if(p.Lookup<0||p.Lookup>2)p.Lookup=0;
        if(p.Family<0||p.Family>3)p.Family=0;
        if(p.ProbeTarget<0||p.ProbeTarget>2)p.ProbeTarget=0;
        if(p.Fragment<0||p.Fragment>2)p.Fragment=0;
        if(!new[]{1280,1400,1500}.Contains(p.Mtu))p.Mtu=1400;
        if(p.Port<1024||p.Port>65535)p.Port=10888;
        int previous=RemoteCount(p),next=0,bytes=0;
        var list=new List<Server>();
        // Bound both parsing work and restored state, even for malformed legacy records.
        int limit=Math.Min(p.Links.Length,Server.MaxServers);
        skipped=p.Links.Length-limit;
        for(int i=0;i<limit;i++){
            try{
                var server=new Server(p.Links[i]);
                int size=Encoding.UTF8.GetByteCount(server.Link);
                if(size>Server.MaxBytes-bytes){skipped++;continue;}
                bytes+=size;
                list.Add(server);
                if(i<previous)next++;
                if(i==p.Selected)p.Selected=list.Count-1;
            }catch(Notice){skipped++;}catch(UriFormatException){skipped++;}
        }
        p.Links=list.Select(x=>x.Link).ToArray();
        p.Selected=Math.Max(0,Math.Min(p.Selected,list.Count-1));
        p.SubscribedCount=next;
        return list;
    }
    static void Commit(Preferences p,List<Server> list,int remote,int index){
        if(list.Count>Server.MaxServers || list.Sum(x=>Encoding.UTF8.GetByteCount(x.Link))>Server.MaxBytes)
            throw new Notice("Слишком много серверов. Удалите лишние и повторите импорт.","Too many servers. Remove unused entries and retry.");
        p.Links=list.Select(x=>x.Link).ToArray();
        p.SubscribedCount=remote;
        p.Selected=Math.Max(0,Math.Min(list.Count-1,index));
    }
    // Returns a new list and only modifies the next version of the preferences.
    public static List<Server> Import(Preferences next,List<Server> current,List<Server> incoming,string url,bool refresh){
        if(incoming==null || incoming.Count==0)
            throw new Notice("Список пуст. Старые серверы сохранены.","Empty list. Previous servers were kept.");
        if(!String.IsNullOrEmpty(url) && !ValidSubscription(url))
            throw new Notice("Нужна прямая HTTPS-ссылка на подписку.","Enter a direct HTTPS subscription URL.");
        int remote=RemoteCount(next);
        Server previous=next.Selected>=0 && next.Selected<current.Count?current[next.Selected]:null;
        var manual=current.Skip(remote).ToList();
        bool online=!String.IsNullOrEmpty(url);
        if(!online){
            var known=new HashSet<string>(manual.Select(x=>x.Link),StringComparer.Ordinal);
            foreach(var s in incoming)if(known.Add(s.Link))manual.Add(s);
        }
        // A manually saved duplicate stays available after an update removes its remote copy.
        var seen=new HashSet<string>(manual.Select(x=>x.Link),StringComparer.Ordinal);
        var source=online?incoming.AsEnumerable():current.Take(remote);
        var combined=source.Where(x=>seen.Add(x.Link)).ToList();
        remote=combined.Count;
        combined.AddRange(manual);
        Server target=refresh&&previous!=null?previous:incoming[0];
        int index=combined.FindIndex(x=>x.Link==target.Link);
        if(index<0)index=combined.FindIndex(x=>x.Protocol==target.Protocol&&x.Host==target.Host&&x.Port==target.Port&&x.Name==target.Name);
        Commit(next,combined,remote,index);
        if(online)next.Subscription=url;
        return combined;
    }
    public static List<Server> Delete(Preferences next,List<Server> current,bool entireSubscription,bool all){
        int remote=RemoteCount(next),at=next.Selected;
        var result=current.ToList();
        if(all){result.Clear();next.Subscription="";remote=0;}
        else if(entireSubscription){
            result.RemoveRange(0,remote);at=Math.Max(0,at-remote);remote=0;next.Subscription="";
        }else if(result.Count>0){
            result.RemoveAt(at);if(at<remote)remote--;
        }
        Commit(next,result,remote,at);
        return result;
    }
}
}
