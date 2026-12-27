using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace J0Vpn {
public sealed class Preferences {
    public int Version = 1; public bool English;
    public string[] Links = new string[0];
    public string Subscription = "";
    public int SubscribedCount = -1;
    public int Selected, Mode, Stack, Policy;
    public int Dns,Family,Lookup,ProbeTarget,Fragment;
    public bool StartHidden,ConnectOnLogon,MinimizeToTray,Advanced;
    public int LastProxyMode=1;
    public int Mtu = 1400;
    public int Port = 10888;
    public List<string> Apps = new List<string>();
}
public sealed class Notice : Exception { public string English; public Notice(string text,string english=null) : base(text) {English=english;} }
public static partial class Codec {
    public static string Decode(string s) {
        s=Regex.Replace(s,@"\s","").Replace('-','+').Replace('_','/');
        return new UTF8Encoding(false,true).GetString(Convert.FromBase64String(s.PadRight((s.Length+3)/4*4,'=')));
    }
}
public sealed class Server {
    internal const int MaxServers=500, MaxBytes=2000000, MaxLinkLength=16000;
    public string Name, Host, Id, Link, Transport, Security, Protocol;
    public int Port;
    string method;
    readonly Dictionary<string,string> q = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    string Q(string k,string d=""){ string v; return q.TryGetValue(k,out v) && v!="" ? v : d; }
    public override string ToString(){return Name+"   ·   "+Protocol.ToUpperInvariant()+" / "+Transport.ToUpperInvariant()+" / "+Security.ToUpperInvariant();}

    static Notice InvalidLink(){
        return new Notice("Проверьте протокол, данные доступа, адрес и порт сервера.","Check the protocol, credentials, server address and port.");
    }
    static Notice InvalidOptions(){
        return new Notice("Ссылка содержит неподдерживаемые параметры подключения.","The link contains unsupported connection options.");
    }
    void ReadQuery(string query) {
        foreach(string pair in query.TrimStart('?').Split('&')){
            if(pair=="")continue;
            int n=pair.IndexOf('=');
            if(n<=0 || n>64 || q.Count>=64)throw InvalidOptions();
            string key=Uri.UnescapeDataString(pair.Substring(0,n)),value=Uri.UnescapeDataString(pair.Substring(n+1));
            if(key.Any(char.IsControl)||value.Any(char.IsControl)||q.ContainsKey(key))
                throw new Notice("Некорректные или повторяющиеся параметры.","Malformed or duplicate parameters.");
            if((key.Equals("allowInsecure",StringComparison.OrdinalIgnoreCase) || key.Equals("insecure",StringComparison.OrdinalIgnoreCase))
                && value!="0" && !value.Equals("false",StringComparison.OrdinalIgnoreCase))
                throw new Notice("Неподдерживаемые параметры проверки TLS.","Unsupported TLS validation options.");
            if((key.Equals("sni",StringComparison.OrdinalIgnoreCase) || key.Equals("peer",StringComparison.OrdinalIgnoreCase))
                && value!="" && (value.Length>254 || value.Contains("%") || Uri.CheckHostName(value)==UriHostNameType.Unknown))throw InvalidOptions();
            q.Add(key,value);
        }
    }
    void Only(params string[] allowed){
        if(q.Keys.Any(key=>!allowed.Contains(key,StringComparer.OrdinalIgnoreCase)))throw InvalidOptions();
    }
    // A provider can accidentally include user info or another link in the display fragment.
    // Keep the original link for authentication. Only the label is exposed to the UI.
    static bool ContainsSecret(string text,string secret){
        return !String.IsNullOrEmpty(secret) && text.IndexOf(secret,StringComparison.OrdinalIgnoreCase)>=0;
    }
    bool Sensitive(string text,string userInfo){
        if(text.Contains("://") || Regex.IsMatch(text,@"(?i)\b(password|pass|token|key|auth|uuid|pbk|sid)\s*="))return true;
        if(ContainsSecret(text,Id) || ContainsSecret(text,userInfo) || ContainsSecret(text,Q("pbk")) || ContainsSecret(text,Q("pqv")))return true;
        if(Q("sid").Length>=6 && ContainsSecret(text,Q("sid")))return true;
        int split=Id.IndexOf(':');
        return Protocol=="hysteria2" && split>=0 && ContainsSecret(text,Id.Substring(split+1));
    }
    void ReadName(Uri u){
        string label=Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
        label=Regex.Replace(label,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]","").Trim();
        if(label.Length==0 || label.Length>95 || Sensitive(label,u.UserInfo) || Sensitive(Uri.UnescapeDataString(label),u.UserInfo))
            label=Sensitive(Host,u.UserInfo)?Protocol.ToUpperInvariant():Host;
        Name=label;
    }
    public Server(string link) {
        if(link==null || link.Length>MaxLinkLength)throw InvalidLink();
        Link=link.Trim();
        Uri u;
        if(Link.Any(char.IsControl) || Link.IndexOf('\ufffd')>=0 || !Uri.TryCreate(Link,UriKind.Absolute,out u)
            || u.Host=="" || u.UserInfo=="" || u.AbsolutePath!="/" || u.HostNameType==UriHostNameType.Basic)throw InvalidLink();
        try{
            ReadProfile(u);
            ReadName(u);
        }catch(UriFormatException){throw InvalidLink();}
    }
    void ReadProfile(Uri u) {
        switch(u.Scheme){
            case "vless": case "trojan": Protocol=u.Scheme; break;
            case "ss": Protocol="shadowsocks"; break;
            case "hy2": case "hysteria2": Protocol="hysteria2"; break;
            default: throw InvalidLink();
        }
        Host=u.IdnHost.Trim('[',']'); Port=u.Port;
        if(Protocol=="hysteria2" && Port==-1){
            // An omitted port defaults to 443. Framework Uri can also return -1 for an explicit :0.
            string endpoint=Link.Substring(Link.IndexOf('@')+1).Split('/','?','#')[0];
            if(endpoint.LastIndexOf(':')>endpoint.LastIndexOf(']'))throw InvalidLink();
            Port=443;
        }
        Id=Uri.UnescapeDataString(u.UserInfo);
        if(Port<1 || String.IsNullOrWhiteSpace(Id) || Id.Any(char.IsControl))throw InvalidLink();
        ReadQuery(u.Query);
        if(Protocol=="shadowsocks"){ReadShadowsocks();return;}
        if(Protocol=="hysteria2"){
            Only("sni","security","insecure","allowInsecure","alpn","type");
            if(!Q("security","tls").Equals("tls",StringComparison.OrdinalIgnoreCase) || Q("alpn","h3")!="h3"
                || !new[]{"quic","hysteria","hysteria2"}.Contains(Q("type","quic").ToLowerInvariant()))throw InvalidOptions();
            Transport="quic";Security="tls";
            return;
        }
        if(Protocol=="vless"){
            // Do not silently drop unsupported pinning, certificate or transport options.
            Only("security","sni","alpn","fp","type","host","path","serviceName","authority","mode","headerType",
                "allowInsecure","insecure","encryption","flow","pbk","sid","spx","pqv");
            Guid uuid;
            if(Guid.TryParse(Id,out uuid)) Id=uuid.ToString();
            else if(Encoding.UTF8.GetByteCount(Id)>30) throw new Notice("Проверьте идентификатор VLESS.","Check your VLESS identifier.");
        }else{
            Only("security","sni","peer","alpn","fp","type","host","path","serviceName","authority","mode","headerType","allowInsecure","insecure");
            if(Q("peer")!="" && Q("sni")!="" && Q("sni")!=Q("peer"))throw InvalidOptions();
        }
        Transport=Q("type","tcp").ToLowerInvariant();
        Security=Q("security",Protocol=="trojan"?"tls":"none").ToLowerInvariant();
        if(Transport=="raw")Transport="tcp";
        if(Transport=="splithttp")Transport="xhttp";
        if(!new[]{"tcp","ws","grpc","xhttp","httpupgrade"}.Contains(Transport))throw InvalidOptions();
        if(Security!="tls" && !(Protocol=="vless" && Security=="reality"))
            throw new Notice("Для Trojan нужен TLS, для VLESS — TLS или REALITY.","Trojan requires TLS. VLESS requires TLS or REALITY.");
        if(Security=="reality" && (Q("pbk")=="" || Q("sni")==""))
            throw new Notice("В ссылке REALITY не хватает pbk или sni.","The REALITY link is missing pbk or sni.");
        if(Security=="reality" && (!Regex.IsMatch(Q("pbk"),@"^[A-Za-z0-9_-]{43}$") || !Regex.IsMatch(Q("sid"),@"^(?:[a-fA-F0-9]{2}){0,8}$")))
            throw new Notice("Проверьте открытый ключ и короткий идентификатор REALITY.","Check the REALITY public key and short ID.");
        if(Q("headerType","none")!="none")throw InvalidOptions();
    }
    // SIP002 encodes method:password as Base64URL or uses percent-escaped user info.
    // AEAD-2022 requires the second representation and a key of the exact size.
    void ReadShadowsocks(){
        if(q.Count!=0)throw InvalidOptions();
        bool encoded=!Id.Contains(":");
        if(encoded){
            if(!Regex.IsMatch(Id,@"^[A-Za-z0-9_-]+={0,2}$"))throw InvalidLink();
            try{
                string plain=Id.Replace('-','+').Replace('_','/');
                byte[] bytes=Convert.FromBase64String(plain.PadRight((plain.Length+3)/4*4,'='));
                Id=new UTF8Encoding(false,true).GetString(bytes);
            }catch(FormatException){throw InvalidLink();}catch(DecoderFallbackException){throw InvalidLink();}
        }
        int sep=Id.IndexOf(':');
        if(sep<1)throw InvalidLink();
        method=Id.Substring(0,sep).ToLowerInvariant();
        Id=Id.Substring(sep+1);
        if(String.IsNullOrWhiteSpace(Id)||Id.Any(char.IsControl))throw InvalidLink();
        switch(method){
            case "aes-128-gcm": case "aes-256-gcm":
            case "chacha20-poly1305": case "chacha20-ietf-poly1305":
            case "xchacha20-poly1305": case "xchacha20-ietf-poly1305":
                Security="aead";break;
            case "2022-blake3-aes-128-gcm": case "2022-blake3-aes-256-gcm": case "2022-blake3-chacha20-poly1305":
                int size=method=="2022-blake3-aes-128-gcm"?16:32;
                try{
                    if(encoded || Id.Any(char.IsWhiteSpace) || Convert.FromBase64String(Id).Length!=size)throw InvalidLink();
                }catch(FormatException){throw InvalidLink();}
                Security="aead-2022";break;
            default:throw new Notice("Поддерживаются только шифры Shadowsocks AEAD и AEAD-2022.","Only Shadowsocks AEAD and AEAD-2022 ciphers are supported.");
        }
        Transport="tcp+udp";
    }
    public static List<Server> Parse(string raw, out int skipped) {
        skipped=0; raw=raw??"";
        if(raw.Length>MaxBytes || Encoding.UTF8.GetByteCount(raw)>MaxBytes)
            throw new Notice("Содержимое подписки превышает 2 МБ.","Subscription exceeds 2 MB.");
        raw=raw.Trim().TrimStart('\ufeff');
        if(raw.IndexOf("://",StringComparison.Ordinal)<0){
            try{raw=Codec.Decode(raw).TrimStart('\ufeff');}
            catch(FormatException){throw InvalidLink();}
            catch(DecoderFallbackException){throw new Notice("В подписке повреждён текст UTF-8.","The subscription contains invalid UTF-8.");}
        }
        if(raw.Count(c=>c=='\n'||c=='\r')>10000)throw new Notice("Слишком много строк подписки.","Too many subscription lines.");
        var list=new List<Server>(); Notice last=null;
        foreach(string row in raw.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).Distinct()){
            if(!row.Contains("://"))continue;
            try{list.Add(new Server(row));}catch(Notice ex){skipped++;last=ex;}catch(UriFormatException){skipped++;}
            if(list.Count>MaxServers)throw new Notice("В списке больше 500 серверов. Импортируйте нужные ссылки отдельно.","Over 500 servers. Import the desired links separately.");
        }
        if(list.Count==0) throw last??new Notice("Нужны ссылки VLESS, Trojan, Shadowsocks или Hysteria 2 в виде текста или Base64.","Enter VLESS, Trojan, Shadowsocks or Hysteria 2 links as text or Base64.");
        return list;
    }
    public D Outbound(string address) {
        if(Protocol=="shadowsocks"){
            return new D{{"protocol","shadowsocks"},{"settings",new {address=address,port=Port,method=method,password=Id}}};
        }
        string sni=Q("sni",Protocol=="trojan"?Q("peer",Host):Host);
        var tls=new D{{"serverName",sni}};
        if(Protocol=="hysteria2"){
            tls["alpn"]=new[]{"h3"};
            return new D{{"protocol","hysteria"},{"settings",new {version=2,address=address,port=Port}},
                {"streamSettings",new {network="hysteria",security="tls",tlsSettings=tls,hysteriaSettings=new {version=2,auth=Id}}}};
        }
        var stream=new D{{"network",Transport},{"security",Security}};
        if(Security=="reality"){
            tls["fingerprint"]=Q("fp","chrome"); tls["publicKey"]=Q("pbk"); tls["shortId"]=Q("sid");
            tls["spiderX"]=Q("spx","/"); if(Q("pqv")!="")tls["mldsa65Verify"]=Q("pqv");
        }else{
            if(Q("fp")!="")tls["fingerprint"]=Q("fp");
            if(Q("alpn")!="")tls["alpn"]=Q("alpn").Split(',');
        }
        stream[Security+"Settings"]=tls;
        if(Transport=="grpc")stream["grpcSettings"]=new {serviceName=Q("serviceName"),authority=Q("authority"),multiMode=Q("mode")=="multi"};
        if(Transport=="ws" || Transport=="httpupgrade" || Transport=="xhttp"){
            var o=new D{{"path",Q("path","/")},{"host",Q("host",sni)}};
            if(Transport=="xhttp")o["mode"]=Q("mode","auto");
            stream[Transport+"Settings"]=o;
        }
        if(Protocol=="trojan"){
            return new D{{"protocol","trojan"},{"settings",new {address=address,port=Port,password=Id}},{"streamSettings",stream}};
        }
        var user=new D{{"address",address},{"port",Port},{"id",Id},{"encryption",Q("encryption","none")}};
        if(Q("flow")!="")user["flow"]=Q("flow");
        return new D{{"protocol","vless"},{"settings",user},{"streamSettings",stream}};
    }
}
 }
