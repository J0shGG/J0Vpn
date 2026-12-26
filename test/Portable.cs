using System;
using System.Linq;
using System.Text;
using J0Vpn;

// Only uses the public portable API. No Windows UI, HTTP, registry or native modules.
public static class PortableTests {
    public static int Main(){
        string raw=String.Join("\n",new[]{
            "vless://11111111-1111-4111-8111-111111111111@example.org:443?security=tls&type=ws#One",
            "trojan://synthetic@service.example.org:443?security=tls#Two",
            "ss://aes-256-gcm:synthetic@ss.example.org:443#Three",
            "hy2://synthetic@hy.example.org:443?sni=hy.example.org#Four"
        });
        foreach(string value in new[]{raw,Convert.ToBase64String(Encoding.UTF8.GetBytes(raw))}){
            int bad;
            var list=Server.Parse(value,out bad);
            if(list.Count!=4||bad!=0||list.Any(x=>x.Outbound(x.Host)==null))return 1;
            var prefs=new Preferences{Links=list.Select(x=>x.Link).ToArray(),Selected=1};
            var copy=Catalog.Restore(prefs,out bad);
            if(copy.Count!=4||bad!=0||copy[prefs.Selected].Protocol!="trojan")return 2;
            if(Catalog.Delete(prefs,copy,false,false).Count!=3)return 3;
        }
        Console.WriteLine("PASS  Portable profile assembly on CLR "+Environment.Version);
        return 0;
    }
}
