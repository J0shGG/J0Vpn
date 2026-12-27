using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using D = System.Collections.Generic.Dictionary<string,object>;
namespace J0Vpn {
public static partial class Codec {
    public static string Write(object data) {return new JavaScriptSerializer {MaxJsonLength=8000000}.Serialize(data);}
    public static T Read<T>(string text) {return new JavaScriptSerializer {MaxJsonLength=8000000}.Deserialize<T>(text);}
}
public static class Plans {
    // Xray 26.12.22 applies this directly on the selected server stream.
    // No additional outbound or direct routing rule is introduced.
    static D FragmentProfile(object outbound) {
        if(!(outbound is D))return null;
        var copy=Codec.Read<D>(Codec.Write(outbound));
        object proto,item;
        if(copy==null || !copy.TryGetValue("protocol",out proto) ||
           !copy.TryGetValue("streamSettings",out item) || !(item is D))return null;
        var stream=(D)item;
        object network,security;
        if(!stream.TryGetValue("network",out network)||!stream.TryGetValue("security",out security)||
            stream.ContainsKey("finalmask") || stream.ContainsKey("sockopt") ||
            copy.ContainsKey("proxySettings"))return null;
        string protocol=proto as string, transport=network as string, protection=security as string;
        if(protocol!="vless" && protocol!="trojan")return null;
        if(protocol=="vless"){
            // Restrict the optional feature to the single-server profiles emitted
            // by Server.Outbound, with the tested TLS/REALITY combinations.
            if(!copy.TryGetValue("settings",out item) || !(item is D))return null;
            var user=(D)item;
            if(!user.ContainsKey("address") || !user.ContainsKey("port") || !user.ContainsKey("id") || user.ContainsKey("vnext"))return null;
            if(!user.TryGetValue("encryption",out item) || !object.Equals(item,"none"))return null;
            if(user.TryGetValue("flow",out item) && (transport!="tcp" || !object.Equals(item,"xtls-rprx-vision")))return null;
        }
        if(protection=="reality"){
            if(protocol!="vless" || transport!="tcp" || !stream.TryGetValue("realitySettings",out item) || !(item is D) || ((D)item).ContainsKey("mldsa65Verify"))return null;
        }else if(protection=="tls"){
            if(!new[]{"tcp","ws","grpc","httpupgrade","xhttp"}.Contains(transport) ||
                !stream.TryGetValue("tlsSettings",out item) || !(item is D))return null;
            var tls=(D)item;
            if(tls.TryGetValue("alpn",out item)){
                var protocols=item as System.Collections.IList;
                if(protocols==null || protocols.Count==0 ||
                    protocols.Cast<object>().Any(a=>!object.Equals(a,"h2") && !object.Equals(a,"http/1.1")))return null;
            }
            if(transport=="xhttp"){
                if(!stream.TryGetValue("xhttpSettings",out item) || !(item is D))return null;
                var xhttp=(D)item;
                if((xhttp.ContainsKey("mode") && !object.Equals(xhttp["mode"],"auto")) ||
                    xhttp.ContainsKey("downloadSettings") || xhttp.ContainsKey("extra"))return null;
            }
        }else return null;
        return copy;
    }
    public static bool CanFragment(Server profile){
        return profile!=null && FragmentProfile(profile.Outbound(profile.Host))!=null;
    }
    public static string Client(Server profile,string ip,int port,string password,Preferences p,int statsPort=0){
        int fragment=p.Fragment!=0 && CanFragment(profile)?p.Fragment:0;
        return Xray(profile.Outbound(ip),port,password,p.Mode==0,fragment,statsPort);
    }
    public static string Xray(object outbound,int port,string password=null,bool udp=true,int fragment=0,int statsPort=0){
        if(fragment<0 || fragment>2)throw new ArgumentOutOfRangeException("fragment");
        if(statsPort!=0 && (statsPort<1024 || statsPort>65535 || statsPort==port))throw new ArgumentOutOfRangeException("statsPort");
        if(fragment!=0){
            var copy=FragmentProfile(outbound);
            if(copy==null)throw new Notice("Фрагментация TLS несовместима с этим профилем. Отключите её или выберите другой сервер.",
                "This profile does not support TLS fragmentation. Turn it off or select another server.");
            var stream=(D)copy["streamSettings"];
            var settings=new {packets="tlshello",lengths=new[]{fragment==1?"128":"64"},delays=new[]{"0"},maxSplit=fragment==1?"2":"4"};
            stream["finalmask"]=new {tcp=new[]{new {type="fragment",settings=settings}}};
            outbound=copy;
        }
        object auth=password==null?(object)new {auth="noauth",udp=udp,ip="127.0.0.1"}:new {auth="password",accounts=new[]{new {user="j0vp",pass=password}},udp=udp,ip="127.0.0.1"};
        var local=new {listen="127.0.0.1",port=port,protocol="socks",tag="j0vp-session",settings=auth};
        if(statsPort==0)return Codec.Write(new {log=new {loglevel="none"},inbounds=new[]{local},outbounds=new[]{outbound}});
        // The API is a second loopback-only listener in this same Xray process.
        // StatsService has no authentication facility; it exposes byte counters only.
        var control=new {listen="127.0.0.1",port=statsPort,protocol="dokodemo-door",tag="j0vp-stats",
            settings=new {address="127.0.0.1",port=statsPort,network="tcp"}};
        return Codec.Write(new {log=new {loglevel="none"},stats=new {},
            api=new {tag="api",services=new[]{"StatsService"}},
            policy=new {system=new {statsInboundUplink=true,statsInboundDownlink=true}},
            inbounds=new object[]{local,control},outbounds=new[]{outbound},
            routing=new {rules=new[]{new {type="field",inboundTag=new[]{"j0vp-stats"},outboundTag="api"}}}});
    }
    public static string Tunnel(int port,string ip,int stack,int policy,IEnumerable<string> paths,string password=null,int dns=0,int mtu=1400){
        if(dns<0||dns>2)throw new ArgumentOutOfRangeException("dns");
        if(mtu!=1280&&mtu!=1400&&mtu!=1500)throw new ArgumentOutOfRangeException("mtu");
        string[] resolvers={"1.1.1.1","9.9.9.9","8.8.8.8"};
        string[] names={"cloudflare-dns.com","dns.quad9.net","dns.google"};
        if(stack<0||stack>2||policy<0||policy>3)throw new ArgumentOutOfRangeException();
        var rules=new List<object>();
        rules.Add(new {port=53,action="hijack-dns"});
        if(policy!=0){
            if(paths==null || paths.Count()>100 || paths.Any(path=>String.IsNullOrWhiteSpace(path) || path.Length>1024 || !Regex.IsMatch(path,@"^[A-Za-z]:\\.+\.exe$",RegexOptions.IgnoreCase) || path.Any(char.IsControl)))
                throw new Notice("Нужны локальные пути к программам .exe.","Select local .exe files.");
            string[] apps=paths.Select(x=>"(?i)^"+Regex.Escape(x).Replace(@"\ "," ").Replace(@"\#","#")+"$").ToArray();
            if(apps.Length==0)throw new Notice("Выберите хотя бы одно приложение.");
            rules.Add(new {process_path_regex=apps,action="route",outbound=policy==2?"direct":"vpn"});
            // Windows DNS often belongs to a shared resolver service. Keep DNS above
            // the app rules. Reject all other unmatched traffic captured by the TUN.
            if(policy==3)rules.Add(new {action="reject"});
        }
        string mask=ip.Contains(":")?"/128":"/32";
        var tun=new {type="tun",interface_name="J0Vpn",address=new[]{"172.29.231.1/30","fd8a:5c31:8::1/126"},
            mtu=mtu,stack=new[]{"mixed","system","gvisor"}[stack],auto_route=true,strict_route=true,route_exclude_address=new[]{ip+mask}};
        var socks=new D{{"type","socks"},{"tag","vpn"},{"server","127.0.0.1"},{"server_port",port},{"version","5"}};
        if(password!=null){socks["username"]="j0vp";socks["password"]=password;}
        return Codec.Write(new {log=new {disabled=true},dns=new {servers=new[]{new {type="https",tag="resolver",server=resolvers[dns],tls=new {enabled=true,server_name=names[dns]},detour="vpn"}},final="resolver"},inbounds=new[]{tun},
            outbounds=policy==1||policy==2?new object[]{socks,new {type="direct",tag="direct"}}:new object[]{socks},
            route=new {auto_detect_interface=true,rules=rules,final=policy==1?"direct":"vpn"}});
    }
}
}
