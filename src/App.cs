using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Net;
using Microsoft.Win32;

[assembly: AssemblyTitle("J0Vpn")]
[assembly: AssemblyDescription("VPN and proxy client for Windows")]
[assembly: AssemblyProduct("J0Vpn")]
[assembly: AssemblyVersion("0.3.7.0")]
[assembly: AssemblyFileVersion("0.3.7.0")]

namespace J0Vpn {
class App {
    [STAThread] public static int Main(string[] args){
        bool restarted=false;
        try {
            if(args.Length>0 && args[0]=="--apply-update")return UpdateInstall.Helper(args);
            if(args.Length>0 && args[0]=="--tun")return Tunnel.Helper(args);
            bool atLogon=args.Length==1&&args[0]=="--startup";
            if(args.Length!=0&&!atLogon)return 2;
            restarted=UpdateInstall.AfterRestart();
            if(atLogon&&!Startup.IsEnabled())return 0;
            bool first;
            using(var mutex=new Mutex(true,@"Local\J0Vpn-ef2a52c13",out first)){
                if(!first){if(!atLogon)MessageBox.Show("J0Vpn уже запущено. / J0Vpn is already running.");return 0;}
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                ProxyState.Restore();
                EngineBundle.Prepare();
                var app=new Application();
                var ui=new PanelUI(Store.Load<Preferences>("settings"),atLogon);
                app.DispatcherUnhandledException+=(o,e)=>{e.Handled=true;ui.Fail(e.Exception);};
                app.SessionEnding+=(o,e)=>ui.EndSession();
                if(!restarted)ui.W.Loaded+=(o,e)=>ui.CheckForUpdates(atLogon);
                UpdateInstall.Ready();
                try{app.Run(ui.W);}finally{ui.Stop();}
                GC.KeepAlive(mutex);
            }
            return 0;
        }catch(Exception e){
            if(!restarted&&(args.Length==0||args[0]=="--startup"))MessageBox.Show("Не удалось запустить J0Vpn. / J0Vpn could not start.\n"+(e is Notice?e.Message+"\n"+((Notice)e).English:e.GetType().Name),"J0Vpn");
            return 1;
        }
    }
}
public partial class PanelUI {
    public Window W;
    Preferences p;
    List<Server> servers=new List<Server>();
    Session session;
    readonly TransferMonitor transfer=new TransferMonitor();
    Stopwatch elapsed=new Stopwatch();
    bool loading,busy;
    DispatcherTimer timer=new DispatcherTimer();
    string T(string ru,string en){return p.English?en:ru;}
    TItem Get<TItem>(string name) where TItem:class{return W.FindName(name) as TItem;}
    Button B(string n){return Get<Button>(n);}
    TextBlock L(string n){return Get<TextBlock>(n);}
    TextBox X(string n){return Get<TextBox>(n);}
    ComboBox C(string n){return Get<ComboBox>(n);}
    void Show(string name,bool v){Get<UIElement>(name).Visibility=v?Visibility.Visible:Visibility.Collapsed;}
    void Say(string s){L("Note").Text=s;}
    void Set(string n,string ru,string en){if(B(n)!=null)B(n).Content=T(ru,en);else L(n).Text=T(ru,en);}
    void Choice(string name,int index,params string[] items){
        C(name).ItemsSource=items;C(name).SelectedIndex=index;
    }
    void Persist(){Store.Save("settings",p);}
    void On(string name,Action act){B(name).Click+=(o,e)=>act();}
    public PanelUI(Preferences pref):this(pref,false){}
    internal PanelUI(Preferences pref,bool atLogon){
        p=pref;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))W=(Window)XamlReader.Load(stream);
        W.Height=Math.Min(W.Height,SystemParameters.WorkArea.Height);
        W.MinHeight=Math.Min(W.MinHeight,SystemParameters.WorkArea.Height);
        W.MinWidth=Math.Min(W.MinWidth,SystemParameters.WorkArea.Width);
        W.Width=Math.Min(W.Width,SystemParameters.WorkArea.Width);
        using(var icon=System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName))if(icon!=null)W.Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        int invalid;
        servers=Catalog.Restore(p,out invalid);
        X("Port").Text=p.Port.ToString();
        Get<RadioButton>("Simple").Checked+=(o,e)=>SetLevel(false);
        Get<RadioButton>("Advanced").Checked+=(o,e)=>SetLevel(true);
        Get<RadioButton>("QuickVpn").Checked+=(o,e)=>QuickMode(0);
        Get<RadioButton>("QuickProxy").Checked+=(o,e)=>QuickMode(p.LastProxyMode);
        BindNetwork();
        BindCatalog();
        BindServers();
        BindAppPicker();
        BindLaunch(atLogon&&invalid==0);
        Translate();
        if(invalid>0)Say(T("Пропущены несовместимые сохранённые ссылки — ","Skipped incompatible saved links — ")+invalid);
        foreach(string name in new[]{"Mode","Policy","Stack"})C(name).SelectionChanged+=(o,e)=>{
            if(loading)return;
            p.Mode=Modes[C("Mode").SelectedIndex];
            if(p.Mode!=0)p.LastProxyMode=p.Mode;
            p.Policy=C("Policy").SelectedIndex;p.Stack=C("Stack").SelectedIndex;
            Refresh();Persist();Hint();
        };
        On("Lang",()=>{p.English=!p.English;Translate();Persist();});
        On("Add",ChooseApps);
        On("Remove",()=>{
            var a=Get<ListBox>("Apps");
            foreach(ListBoxItem row in a.SelectedItems.Cast<ListBoxItem>().ToArray())p.Apps.Remove((string)row.Tag);
            Refresh();Persist();
        });
        On("Power",Toggle);On("Connect",Toggle);
        On("Import",Open);
        On("Cancel",CloseImport);
        On("Paste",PasteLink);
        On("Reveal",()=>ShowLink(!VisibleLink));
        DataObject.AddPastingHandler(Secret,(o,e)=>{e.CancelCommand();PasteLink();});
        On("Save",()=>Import((VisibleLink?X("Input").Text:Secret.Password).Trim(),false));
        On("Update",()=>Import(p.Subscription,true));
        X("Port").LostFocus+=(o,e)=>{int port;if(ValidPort(out port)&&p.Port!=port){p.Port=port;Persist();}};
        W.PreviewKeyDown+=(o,e)=>{
            if(e.Key!=System.Windows.Input.Key.Escape)return;
            if(trialCancel!=null){CancelProbe();return;}
            if(busy)return;
            if(serverRows!=null)CloseServers();
            else if(Get<Grid>("Overlay").IsVisible)CloseImport();
            else if(Get<Grid>("NetworkOverlay").IsVisible)CloseNetwork();
            else if(Get<Grid>("ManageOverlay").IsVisible)CloseCatalog();
            else if(Get<Grid>("PickerOverlay").IsVisible)CloseAppPicker();
            else if(Get<Grid>("LaunchOverlay").IsVisible)CloseLaunch();
            else HidePassword();
        };
        W.Closing+=(o,e)=>{
            if(!exiting && W.IsVisible){
                e.Cancel=true;
                // WPF disallows hiding a window until the close request has been cancelled.
                W.Dispatcher.BeginInvoke(new Action(()=>{if(!exiting&&W.IsVisible)MinimizeToTray();}));
                return;
            }
            timer.Stop();Stop();
        };
        timer.Interval=TimeSpan.FromSeconds(1);timer.Tick+=(o,e)=>{WatchSession();RefreshTransfer();TryInstallUpdate();};
        timer.Start();
    }
    void SetLevel(bool advanced){
        if(loading||busy||p.Advanced==advanced)return;
        // Never hide an invalid draft port that would prevent a connection.
        if(!advanced)X("Port").Text=p.Port.ToString();
        HidePassword();
        p.Advanced=advanced;
        Refresh();Hint();Persist();
    }
    void QuickMode(int mode){
        if(loading||busy||session!=null||p.Advanced||p.Mode==mode)return;
        C("Mode").SelectedIndex=Array.IndexOf(Modes,mode);
    }
    void Translate(){
        loading=true;
        Get<RadioButton>("Simple").Content=T("Простой","Simple");
        Get<RadioButton>("Advanced").Content=T("Продвинутый","Advanced");
        Get<RadioButton>("QuickProxy").Content=T("Прокси","Proxy");
        NetworkLanguage();
        PickerLanguage();
        LaunchLanguage();
        UpdateLanguage();
        Set("Lang","EN","RU");B("Lang").ToolTip=T("English","Русский");
        Set("Update","Обновить","Refresh");Set("Import","＋  Добавить сервер","＋  Add server");
        Set("Heading","Подключение","Connection");Set("ServerLabel","Сервер","Server");Set("Clear","Управление","Manage");
        Set("ModeLabel","Режим работы","Connection mode");Set("StackLabel","Стек туннеля","Tunnel stack");
        Set("AddressLabel","Локальный адрес","Local address");Set("PortLabel","Локальный порт","Local port");
        Set("RulesLabel","Через VPN","Route through VPN");Set("Add","＋  Файл .exe","＋  .exe file");Set("Remove","Убрать","Remove");
        Set("TitleImport","Добавить сервер","Add server");
        Set("HelpImport","Вставьте HTTPS-ссылку на подписку или ссылки VLESS, Trojan, Shadowsocks и Hysteria 2. Для нескольких серверов укажите по одной ссылке в строке.","Paste an HTTPS subscription URL or VLESS, Trojan, Shadowsocks or Hysteria 2 links, one per line.");
        Set("Paste","Вставить","Paste");Set("Save","Импортировать","Import");Set("Cancel","Отмена","Cancel");
        Choice("Mode",Array.IndexOf(Modes,p.Mode),T("VPN для Windows (TUN)","Windows VPN (TUN)"),T("Локальный прокси с паролем","Password-protected local proxy"),T("Системный прокси","System proxy"),T("Локальный прокси без пароля","Local proxy without password"));
        Choice("Stack",p.Stack,T("Смешанный","Mixed"),T("Системный","System"),"gVisor");
        Choice("Policy",p.Policy,T("Все приложения","All apps"),T("Только выбранные","Selected apps only"),T("Все, кроме выбранных","All except selected apps"),T("Выбранные через VPN, остальным запрет","Selected via VPN, block others"));
        loading=false;Refresh();Hint();
    }
    void Hint(){
        if(held){Say(T("Ядро остановлено. Туннель пока открыт. Отключение вернёт обычный маршрут, блокировка утечек не гарантируется.","The core stopped. The tunnel is still up. Disconnecting restores normal routing. Leak protection is not guaranteed."));return;}
        if(session!=null&&p.Mode==0&&p.Policy==3){
            Say(T("Туннель отклоняет соединения других программ, кроме DNS. При остановке VPN прямой доступ возможен.","The tunnel rejects other apps’ traffic except DNS. Direct connections may resume when VPN stops."));return;
        }
        if(session!=null)Say(p.Mode==2||p.Mode==3?T("Укажите в приложении HTTP или SOCKS5 на ","Set the HTTP or SOCKS5 proxy in your app to ")+"127.0.0.1:"+p.Port:
            T("Режим активен. Доступ в интернет через сервер не проверен. Автоблокировки при обрыве нет.","Mode active. Internet access through the server is unverified. No kill switch."));
        else Say(servers.Count==0?T("Начните с кнопки «Добавить сервер». Понадобится ссылка от провайдера.","Select Add server to start. You will need a link from your provider."):
            T("Перед запуском VPN отключите другие VPN и системный прокси. Крестик свернёт окно в трей.","Turn off other VPNs and system proxies before starting VPN. Closing the window hides it in the tray."));
    }
    void Refresh(){
        bool active=session!=null,has=servers.Count>0;
        Get<RadioButton>(p.Advanced?"Advanced":"Simple").IsChecked=true;
        Get<RadioButton>(p.Mode==0?"QuickVpn":"QuickProxy").IsChecked=true;
        Get<Border>("InterfaceLevel").IsEnabled=!busy;
        Show("QuickModes",!p.Advanced);Show("AdvancedSettings",p.Advanced);
        Show("Network",p.Advanced);Show("LaunchOptions",p.Advanced);
        Show("TunStack",p.Mode==0);Show("Local",p.Mode!=0);Show("Rules",p.Mode==0);Show("AppPanel",p.Mode==0&&p.Policy!=0);
        Show("Update",!String.IsNullOrEmpty(p.Subscription));Show("Clear",has||!String.IsNullOrEmpty(p.Subscription));
        ServerButton();
        Get<StackPanel>("Settings").IsEnabled=!busy&&!active;
        B("Import").IsEnabled=B("Update").IsEnabled=!active&&!busy;
        B("Lang").IsEnabled=B("Power").IsEnabled=B("Connect").IsEnabled=!busy;
        string action=active?T("Отключить","Disconnect"):has?T("Подключить","Connect"):T("Добавить сервер","Add server");
        B("Connect").Content=action;B("Power").ToolTip=action;System.Windows.Automation.AutomationProperties.SetName(B("Power"),action);
        L("State").Text=active?T("Запущено","Running"):T("Отключено","Disconnected");
        B("Power").Background=active?Brushes.DarkGray:Brushes.WhiteSmoke;
        if(!active)L("Time").Text="00:00:00";
        B("Remove").IsEnabled=false;
        L("Location").Text=has?servers[p.Selected].Name:T("Сервер не выбран","No server selected");
        L("Detail").Text=!p.Advanced?(p.Mode==0?"VPN":T("Прокси","Proxy")):has?servers[p.Selected].Protocol.ToUpperInvariant()+"  /  "+servers[p.Selected].Transport.ToUpperInvariant()+"  /  "+servers[p.Selected].Security.ToUpperInvariant():T("Подписка или ссылка","Subscription or link");
        NetworkState(active,has);
        RefreshTransfer();
        B("LaunchOptions").IsEnabled=!busy;
        RefreshTray();
        var list=Get<ListBox>("Apps");list.Items.Clear();
        foreach(string path in p.Apps)list.Items.Add(new ListBoxItem{Tag=path,ToolTip=path,Content=Path.GetFileName(path),Padding=new Thickness(7,3,7,3)});
        string explanation=p.Mode==3?
        T("HTTP и SOCKS5 по TCP. После подключения появится пароль на один сеанс.","HTTP and SOCKS5 over TCP. A session password is available after you connect."):
        p.Mode==2?T("HTTP и SOCKS5 по TCP доступны без пароля. Укажите локальный адрес и порт в нужной программе.","HTTP and SOCKS5 over TCP are available to local apps without a password. Enter this address and port in your app."):
        p.Mode==1?T("Только программы, использующие прокси Windows. Локальный порт доступен без пароля. Правила для .exe работают в режиме VPN.","Only apps using the Windows proxy. Local port has no password. Select VPN to apply per-app rules."):
        p.Policy==0?T("Нужны права администратора. ","Administrator access required. ")+
        (p.Stack==0?T("Системный TCP, UDP через gVisor.","System TCP and gVisor UDP."):
        p.Stack==1?T("Системный стек для TCP и UDP.","System TCP and UDP."):T("Стек gVisor для TCP и UDP.","gVisor TCP and UDP.")):
        p.Policy==3?T("Другие соединения в TUN отклоняются. После отключения запрет снимается.","Other connections captured by TUN are rejected until disconnect."):
        T("Добавьте и вспомогательные .exe.","Include network helpers.")+
        (p.Policy==1?T(" Прочие идут напрямую."," Other apps connect directly."):T(" Прочие идут через VPN."," Other apps use VPN."));
        L("Scope").Text=p.Mode==0?
            (p.Policy==0?T("VPN для всех приложений. Windows запросит разрешение при подключении.","VPN for all apps. Windows will ask for permission when you connect."):
            C("Policy").Text+T(". Список приложений можно изменить в продвинутом режиме.",". Edit the app list in Advanced mode.")):
            p.Mode==1?T("Для программ, использующих прокси Windows. Локальный порт доступен без пароля.","For apps using the Windows proxy. The local port has no password."):
            T("Локальный прокси для отдельных программ. Адрес ","Local proxy for individual apps. Address ")+
                "127.0.0.1:"+p.Port+(p.Mode==3?T(". Пароль появится после подключения.",". A password is shown after connecting."):T(". Без пароля.",". No password."));
        L("Explain").Text=explanation+(p.Mode==0?T(" DNS через VPN для всех — "," DNS via VPN for all apps — ")+ResolverNames[p.Dns]+".":"");
    }
    void RefreshTransfer(){
        var rate=session==null?TransferRate.Unavailable:transfer.Sample();
        string rx=rate.Available?rate.RxText(p.English):session==null?TransferFormat.Rate(0,p.English):"—";
        string tx=rate.Available?rate.TxText(p.English):session==null?TransferFormat.Rate(0,p.English):"—";
        L("Speed").Text="↓ "+rx+"   ↑ "+tx;
        L("Speed").ToolTip=T("Скорость данных через J0Vpn без учёта служебных сетевых заголовков. Прямой трафик исключений не учитывается.","Data rate through J0Vpn, excluding protocol overhead. Direct traffic from exclusions is not counted.");
    }
    void ChooseApps(){
        var dialog=new OpenFileDialog{Title=T("Выберите приложения","Select apps"),Filter=T("Программы","Applications")+" (*.exe)|*.exe",Multiselect=true};
        if(dialog.ShowDialog(W)!=true)return;
        AddAppPaths(dialog.FileNames);
    }
    PasswordBox Secret {get{return Get<PasswordBox>("Secret");}}
    bool VisibleLink {get{return X("Input").Visibility==Visibility.Visible;}}
    void PasteLink(){
        try{
            string text=Clipboard.GetText().Trim();
            if(text.Length==0){Set("ImportNote","В буфере обмена нет текста.","The clipboard contains no text.");return;}
            if(text.Length>2000000){Set("ImportNote","Текст слишком длинный.","The text is too long.");return;}
            if(VisibleLink)X("Input").Text=text;
            else if(text.Length>Secret.MaxLength){
                Set("ImportNote","Для такого длинного списка выберите «Показать текст» и вставьте ещё раз.","Choose Show text and paste again to import a list this long.");
                return;
            }else Secret.Password=text;
            Set("ImportNote","Вставлено. Ссылки добавятся к списку. Новая подписка заменит предыдущую.","Pasted. Links will be added to your list. A new subscription replaces the previous one.");
        }catch{Set("ImportNote","Не удалось прочитать буфер обмена.","Cannot read the clipboard.");}
    }
    void ShowLink(bool show){
        if(!show&&X("Input").Text.Length>Secret.MaxLength){
            Set("ImportNote","Список слишком длинный для скрытого ввода. Импортируйте его или нажмите «Отмена».","Too long for masked entry. Import this list or select Cancel.");
            return;
        }
        if(show!=VisibleLink){
            if(show){X("Input").Text=Secret.Password;Secret.Clear();}
            else{Secret.Password=X("Input").Text;X("Input").Clear();}
        }
        Show("Input",show);Show("Secret",!show);
        Set("Reveal",show?"Скрыть текст":"Показать текст",show?"Hide text":"Show text");
        Set("EntryLabel",show?"Ссылки":"Скрытый ввод",show?"Links":"Masked input");
        if(show)X("Input").Focus();else Secret.Focus();
    }
    void Open(){
        Set("ImportNote","Вставляйте ссылки из доверенного источника. Новая подписка заменит предыдущую. Серверы, добавленные вручную, сохранятся.","Use a trusted source. A new subscription replaces your previous subscription. Manually added servers will stay.");
        Show("Overlay",true);Get<Grid>("Body").IsEnabled=false;ShowLink(false);
    }
    void CloseImport(){Show("Overlay",false);Get<Grid>("Body").IsEnabled=true;X("Input").Clear();Secret.Clear();ShowLink(false);}
    public void Fail(Exception ex){
        if(exiting)return;
        RestoreFromTray();
        if(serverRows!=null)CloseServers();
        if(Get<Grid>("LaunchOverlay").Visibility==Visibility.Visible)CloseLaunch();
        var notice=ex as Notice;
        string message=notice!=null?Messages.Text(notice,p.English):ex is WebException?
        T("Не удалось загрузить подписку. Проверьте адрес и соединение.","Subscription unavailable. Check your URL and connection."):
        ex is System.Net.Sockets.SocketException?T("Сервер недоступен. Проверьте сеть и адрес.","Server unavailable. Check the network and server address."):
        T("Не удалось выполнить операцию. Проверьте права доступа и настройки.","Operation failed. Check permissions and settings.")+" ("+ex.GetType().Name+")";
        if(Get<Grid>("NetworkOverlay").Visibility==Visibility.Visible)CloseNetwork();
        if(Get<Grid>("ManageOverlay").Visibility==Visibility.Visible)CloseCatalog();
        if(Get<Grid>("Overlay").Visibility==Visibility.Visible)L("ImportNote").Text=message;else Say(message);
    }
    async void Import(string input,bool update){
        if(busy)return;
        busy=true;Refresh();Get<Grid>("Overlay").IsEnabled=false;
        if(update)Say(T("Обновление…","Updating…"));else Set("ImportNote","Импорт…","Importing…");
        try{
            int skipped=0;
            bool online=input.StartsWith("https://",StringComparison.OrdinalIgnoreCase);
            var results=await Task.Run(()=>Server.Parse(online?Subscription.Get(input,p.Lookup):input,out skipped));
            AcceptServers(results,online?input:"",update,skipped);
        }catch(Exception ex){Fail(ex);}finally{Get<Grid>("Overlay").IsEnabled=true;FinishOperation();}
    }
    bool ValidPort(out int port){return int.TryParse(X("Port").Text,out port)&&port>=1024&&port<=65535;}
    async void Toggle(){
        if(busy)return;
        if(session!=null){Stop();Refresh();Hint();return;}
        if(servers.Count==0){Open();return;}
        int port;
        if(!Ready(out port)){RestoreFromTray();return;}
        p.Port=port;Persist();busy=true;Refresh();
        L("State").Text=T("Запуск…","Starting…");Say(T("Проверка настроек и запуск ядра…","Checking settings and starting the core…"));
        var next=new Session();
        try{
            await Task.Run(()=>next.Start(p,servers[p.Selected]));
            if(!next.Alive&&!next.TunnelHeld)throw new Notice("Сеанс прерван при запуске.","Session stopped during startup.");
            transfer.Start(next);session=next;held=next.TunnelHeld;elapsed.Restart();if(held)elapsed.Stop();Hint();
        }catch(Exception ex){try{next.Dispose();}finally{Fail(ex);}}
        finally{FinishOperation();}
    }
    void FinishOperation(){
        busy=false;
        if(exiting)W.Close();else Refresh();
    }
    public void Stop(){
        transfer.Stop();CancelProbe();HidePassword();held=false;
        var prev=session;session=null;elapsed.Stop();
        if(prev!=null)prev.Dispose();
    }
}
}
