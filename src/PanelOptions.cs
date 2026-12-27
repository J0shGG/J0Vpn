using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace J0Vpn {
public partial class PanelUI {
    static readonly int[] MtuChoices={1280,1400,1500};
    static readonly string[] ResolverNames={"Cloudflare","Quad9","Google"};
    static readonly int[] Modes={0,3,1,2};
    DateTime hideAt;
    bool held;
    System.Net.HttpWebRequest activeProbe;
    CancellationTokenSource trialCancel;
    void ProbeLabels(){
        string host=ConnectionProbe.Host(p.ProbeTarget);
        B("Probe").Content=trialCancel==null?T("Проверить доступ к ","Test access to ")+host:T("Отменить тест","Cancel test");
        B("Probe").ToolTip=trialCancel!=null?null:
            T("Один запрос HTTPS через выбранный сервер, без входа в аккаунт и изменения сети Windows. Сайт видит адрес выхода.",
              "One HTTPS request via the selected server, without signing in or changing Windows network settings. The site sees the exit address.");
    }
    void ProbeResult(long ms,string host){
        if(ms<0){
            Say(T("Нет ответа от ","No response from ")+host+
                T(". Проверьте другой сервер или выберите другой сайт в разделе «Сеть».",". Try another server or select a different site in Network settings."));
        }else{
            Say(T("Ответ от ","Reached ")+host+T(" через сервер за "," via this server in ")+ms+
                T(" мс. Это не проверка всех маршрутов и DNS."," ms. This does not verify all app routes or DNS."));
        }
    }
    async void ProbeSession(){
        if(trialCancel!=null){
            trialCancel.Cancel();B("Probe").IsEnabled=false;
            Say(T("Завершаю проверку…","Stopping the test…"));return;
        }
        if(servers.Count==0||held||busy||activeProbe!=null)return;
        string host=ConnectionProbe.Host(p.ProbeTarget);
        Say(T("Проверяю доступ к ","Checking access to ")+host+T(" через выбранный сервер…"," through this server…"));
        var current=session;
        if(current==null){
            var selected=servers[p.Selected];
            var settings=p;
            using(var cancel=new CancellationTokenSource()){
                trialCancel=cancel;busy=true;Refresh();
                try{
                    long ms=await Task.Run(()=>ConnectionProbe.Trial(selected,settings,cancel.Token));
                    if(!cancel.IsCancellationRequested)ProbeResult(ms,host);
                }catch(Exception e){if(!cancel.IsCancellationRequested)Fail(e);}
                finally{
                    if(cancel.IsCancellationRequested)Say(T("Проверка отменена.","Test cancelled."));
                    trialCancel=null;FinishOperation();
                }
            }
            return;
        }
        System.Net.HttpWebRequest req;
        try{req=current.PrepareProbe(p.ProbeTarget);}catch(Exception e){Fail(e);return;}
        activeProbe=req;
        B("Probe").IsEnabled=false;
        try{
            long ms=await Task.Run(()=>ConnectionProbe.Run(req));
            if(session==current&&current.Alive)ProbeResult(ms,host);
        }catch(Exception){if(session==current&&!held)Say(T("Не удалось выполнить проверку.","The check could not be completed."));}
        finally{if(activeProbe==req){activeProbe=null;B("Probe").IsEnabled=true;}}
    }
    void CancelProbe(){
        if(trialCancel!=null)trialCancel.Cancel();
        if(activeProbe!=null){var req=activeProbe;activeProbe=null;req.Abort();}
        B("Probe").IsEnabled=true;
    }
    void BindNetwork(){
        On("Network",()=>{
            if(busy||session!=null)return;
            bool compatible=servers.Count>0&&Plans.CanFragment(servers[p.Selected]);
            C("Fragment").IsEnabled=compatible;
            C("Fragment").SelectedIndex=compatible?p.Fragment:0;
            L("FragmentInfo").Text=compatible?
                T("Делит начальное сообщение TLS на части. Включайте только при необходимости.","Splits the first TLS message into records. Enable only if needed."):
                T("Выберите совместимый сервер VLESS или Trojan. Для других профилей фрагментация не применяется.","Choose a compatible VLESS or Trojan server. Other profiles skip fragmentation.");
            C("Family").SelectedIndex=p.Family;
            C("ProbeTarget").SelectedIndex=p.ProbeTarget;
            C("Lookup").SelectedIndex=p.Lookup;
            C("Dns").SelectedIndex=p.Dns;
            C("Mtu").SelectedIndex=Array.IndexOf(MtuChoices,p.Mtu);
            Show("NetworkOverlay",true);
            Get<Grid>("Body").IsEnabled=false;
            C("Family").Focus();
        });
        On("NetCancel",CloseNetwork);
        On("NetReset",()=>{
            C("Fragment").SelectedIndex=0;
            C("Family").SelectedIndex=0;
            C("ProbeTarget").SelectedIndex=0;
            C("Lookup").SelectedIndex=0;
            C("Dns").SelectedIndex=0;
            C("Mtu").SelectedIndex=1;
        });
        On("NetSave",()=>{
            var next=Codec.Read<Preferences>(Codec.Write(p));
            if(C("Fragment").IsEnabled)next.Fragment=C("Fragment").SelectedIndex;
            next.Dns=C("Dns").SelectedIndex;
            next.Family=C("Family").SelectedIndex;
            next.ProbeTarget=C("ProbeTarget").SelectedIndex;
            next.Lookup=C("Lookup").SelectedIndex;
            next.Mtu=MtuChoices[C("Mtu").SelectedIndex];
            Store.Save("settings",next);
            if(p.Lookup!=next.Lookup||p.Family!=next.Family)latencies.Clear();
            p=next;
            CloseNetwork();
            Refresh();
            Say(T("Настройки сети сохранены.","Network settings saved."));
        });
        On("ShowPass",()=>{
            if(session==null || p.Mode!=3 || String.IsNullOrEmpty(session.LocalPassword))return;
            if(X("SessionPass").Visibility==Visibility.Visible){HidePassword();return;}
            hideAt=DateTime.UtcNow.AddSeconds(20);
            X("SessionPass").Text=session.LocalPassword;
            Show("SessionPass",true);
            Set("ShowPass","Скрыть пароль","Hide password");
            X("SessionPass").Focus();
            X("SessionPass").SelectAll();
        });
        On("CheckProfile",CheckProfile);
        On("Probe",ProbeSession);
        W.Deactivated+=(o,e)=>HidePassword();
    }
    void CloseNetwork(){
        Show("NetworkOverlay",false);
        Get<Grid>("Body").IsEnabled=true;
        B("Network").Focus();
    }
    void HidePassword(){
        X("SessionPass").Clear();
        Show("SessionPass",false);
        Set("ShowPass","Показать пароль на 20 секунд","Show password for 20 seconds");
    }
    void NetworkLanguage(){
        Set("NetworkLabel","Сеть","Network");
        Set("FragmentLabel","Фрагментация TLS","TLS fragmentation");
        Choice("Fragment",p.Fragment,T("Выключена","Off"),T("Две части","Two parts"),T("Четыре части","Four parts"));
        Set("NetTitle","Настройки сети","Network settings");
        Set("NetHelp","Сначала оставьте значения по умолчанию. Меняйте их, если конкретная сеть работает нестабильно.","Start with the defaults. Adjust these options if a particular network is unstable.");
        Set("FamilyLabel","Адрес сервера","Server address family");
        Set("ProbeLabel","Сайт для проверки","Test site");
        Choice("ProbeTarget",p.ProbeTarget,ConnectionProbe.Host(0),ConnectionProbe.Host(1),ConnectionProbe.Host(2));
        Choice("Family",p.Family,T("Сначала IPv4 (авто)","Automatic (IPv4 first)"),T("Сначала IPv6","Prefer IPv6"),T("Только IPv4","IPv4 only"),T("Только IPv6","IPv6 only"));
        Set("LookupLabel","DNS для адресов сервера и подписки","DNS for server and subscription addresses");
        Choice("Lookup",p.Lookup,T("Системный DNS","System DNS"),"Cloudflare  ·  HTTPS","Google  ·  HTTPS");
        Set("FamilyInfo","До старта VPN выбранный сервис видит ваш IP и имена узлов. При ошибке HTTPS клиент не переходит на системный DNS.","Before VPN starts, the resolver sees your IP and hostnames. HTTPS lookup never falls back to system DNS.");
        Set("NetTunLabel","Только для VPN (TUN)","VPN (TUN) only");
        Set("DnsLabel","DNS через HTTPS","DNS over HTTPS");
        Choice("Dns",p.Dns,"Cloudflare  ·  1.1.1.1","Quad9  ·  9.9.9.9","Google  ·  8.8.8.8");
        Choice("Mtu",Array.IndexOf(MtuChoices,p.Mtu),"1280","1400","1500");
        Set("DnsInfo","DNS на порту 53 идёт через туннель к выбранному сервису для всех приложений. Собственный защищённый DNS браузера обрабатывается отдельно.","Port 53 DNS goes through the tunnel to this resolver for all apps. Browsers can use their own encrypted DNS separately.");
        Set("MtuInfo","MTU задаёт размер пакетов. Если сайты загружаются не полностью, попробуйте 1280.","MTU sets the packet size. If websites load only partially, try 1280.");
        Set("NetReset","По умолчанию","Reset");
        Set("NetCancel","Отмена","Cancel");
        Set("NetSave","Сохранить","Save");
        Set("CheckProfile","Проверить настройки","Check settings");
        B("CheckProfile").ToolTip=T("Проверить конфигурацию без подключения к серверу","Validate the configuration offline");
        Set("CredentialsTitle","Логин прокси","Proxy username");
        Set("AccessHelp","Укажите этот логин и пароль в приложении. При следующем подключении пароль изменится.","Enter this login and password in your app. A new password is generated for each session.");
        Set("ProxyWarning","Не отправляйте пароль другим людям. Если скопируете его, он может сохраниться в истории буфера обмена.","Keep your password private. Copying it may store it in your clipboard history.");
        HidePassword();
    }
    void NetworkState(bool active,bool has){
        B("Network").IsEnabled=!busy&&!active;
        Show("CheckProfile",p.Advanced&&has&&!active);
        Show("Probe",p.Advanced&&has&&!held);
        ProbeLabels();
        B("Probe").IsEnabled=activeProbe==null&&(!busy||trialCancel!=null);
        Show("Credentials",active&&p.Mode==3);
        Show("ProxyWarning",active&&p.Mode==3);
        if(!active||p.Mode!=3)HidePassword();
        if(held)L("State").Text=T("Сбой ядра","Core stopped");
    }
    void WatchSession(){
        if(DateTime.UtcNow>=hideAt&&X("SessionPass").Visibility==Visibility.Visible)HidePassword();
        if(session==null||busy)return;
        if(!session.Alive){
            if(session.TunnelHeld){
                if(!held){held=true;elapsed.Stop();Refresh();Hint();RestoreFromTray();}
                return;
            }
            Stop();Refresh();RestoreFromTray();
            Say(T("Сеанс прерван. Прямой доступ в сеть возможен. Проверьте подключение.","Session stopped. Direct traffic may be possible. Check your connection."));
            return;
        }
        L("Time").Text=elapsed.Elapsed.ToString(@"hh\:mm\:ss");
    }
    bool Ready(out int port){
        if(!ValidPort(out port)){Say(T("Укажите порт от 1024 до 65535.","Select a port from 1024 to 65535."));return false;}
        if(p.Mode==0 && p.Policy!=0 && (p.Apps.Count==0||p.Apps.Any(a=>!ApplicationPaths.Supported(a)||!File.Exists(a)))){
            Say(T("Проверьте список приложений. Укажите существующие .exe.","Check your app list. Select existing .exe files."));return false;
        }
        return true;
    }
    async void CheckProfile(){
        if(busy||session!=null||servers.Count==0)return;
        int port;if(!Ready(out port))return;
        busy=true;Refresh();
        Say(T("Проверяю локальную конфигурацию…","Validating local settings…"));
        try{
            Server selected=servers[p.Selected];
            await Task.Run(()=>{
                // Check the precise protocol and routing settings. Never dial the provider during a check.
                var testAddress=p.Family==3?"2001:db8::1":"192.0.2.1";
                string secret=(p.Mode==0||p.Mode==3)?Guid.NewGuid().ToString("N"):null;
                Core.Check(Core.Xray,Plans.Client(selected,testAddress,port,secret,p));
                if(p.Mode==0)Core.Check(Core.Box,Plans.Tunnel(port,testAddress,p.Stack,p.Policy,p.Apps,secret,p.Dns,p.Mtu));
            });
            Say(T("Ядра приняли настройки. Доступность сервера нужно проверить после подключения.","Configuration accepted. Check the server after connecting."));
        }catch(Exception e){Fail(e);}finally{FinishOperation();}
    }
}
}
