using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace J0Vpn {
static class UiTests {
    static PanelUI ui;
    static T Part<T>(string name) where T:class{return ui.W.FindName(name) as T;}
    static void Check(bool state,string text){if(!state)throw new InvalidOperationException(text);}
    static void Click(string name){
        var b=Part<Button>(name);
        Check(b!=null && b.IsEnabled && b.Visibility==Visibility.Visible,"Disabled button "+name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Pump(Func<bool> done){
        var watch=Stopwatch.StartNew();
        while(!done()){
            if(watch.ElapsedMilliseconds>18000)throw new TimeoutException("UI dispatch");
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(10);
        }
    }
    static void Settings(){
        Check(Part<TextBlock>("Speed")!=null&&Part<TextBlock>("Speed").Text.Contains("0"),"Initial transfer rate");
        Check(Part<RadioButton>("Simple").IsChecked==true&&Part<Button>("Network").Visibility==Visibility.Collapsed,"Simple default");
        Part<RadioButton>("QuickProxy").IsChecked=true;
        Check(Store.Load<Preferences>("settings").Mode==1,"Quick system proxy");
        Part<RadioButton>("QuickVpn").IsChecked=true;
        Check(Store.Load<Preferences>("settings").Mode==0,"Quick VPN");
        Part<RadioButton>("Advanced").IsChecked=true;
        Check(Part<Button>("Network").Visibility==Visibility.Visible,"Advanced settings");
        Part<ComboBox>("Mode").SelectedIndex=1;
        Part<RadioButton>("Simple").IsChecked=true;
        Part<RadioButton>("QuickVpn").IsChecked=true;
        Part<RadioButton>("QuickProxy").IsChecked=true;
        Check(Store.Load<Preferences>("settings").Mode==3,"Remember local authenticated proxy");
        Part<RadioButton>("QuickVpn").IsChecked=true;
        Part<RadioButton>("Advanced").IsChecked=true;
        Click("Lang");
        Check(Part<TextBlock>("Heading").Text=="Connection","English");
        Click("Network");
        Part<ComboBox>("Mtu").SelectedIndex=0;
        Part<ComboBox>("Family").SelectedIndex=1;
        Part<ComboBox>("ProbeTarget").SelectedIndex=2;
        Part<ComboBox>("Dns").SelectedIndex=2;
        Part<ComboBox>("Lookup").SelectedIndex=1;
        Click("NetSave");
        var saved=Store.Load<Preferences>("settings");
        Check(saved.English && saved.Mtu==1280 && saved.Family==1 && saved.Dns==2 && saved.Lookup==1 && saved.ProbeTarget==2,"Network save");
        Click("Network");Click("NetReset");Click("NetCancel");
        Click("Network");Check(Part<ComboBox>("Mtu").SelectedIndex==0,"Cancel changed MTU");
        Click("NetReset");Click("NetSave");
        Check(Store.Load<Preferences>("settings").Mtu==1400 && Store.Load<Preferences>("settings").ProbeTarget==0,"Defaults");
        Click("Lang");Check(Part<TextBlock>("Heading").Text=="Подключение","Russian");
        Console.WriteLine("PASS  Network options, defaults, cancellation and RU/EN persistence");
    }
    static void Import(){
        Click("Import");
        Check(Part<PasswordBox>("Secret").Visibility==Visibility.Visible,"Missing password box");
        string server="vless://11111111-1111-4111-8111-111111111111@example.org:443?security=tls&type=ws#Local%20sample";
        Part<PasswordBox>("Secret").Password=server;
        Click("Reveal");Check(Part<TextBox>("Input").Text==server,"Reveal");
        Click("Reveal");Check(Part<TextBox>("Input").Text.Length==0,"Hidden input not cleared");
        Click("Save");Pump(()=>Part<Grid>("Overlay").IsEnabled);
        Check(Part<Grid>("Overlay").Visibility==Visibility.Collapsed && Part<PasswordBox>("Secret").Password.Length==0,"Secret retention");
        Check(Part<TextBlock>("Location").Text=="Local sample","Import failed");
        Click("Import");
        Part<PasswordBox>("Secret").Password="trojan://synthetic@service.example.org:443?security=tls#Second";
        Click("Save");Pump(()=>Part<Grid>("Overlay").IsEnabled);
        Click("Servers");
        var rows=Part<ListBox>("ServerList");
        Check(rows.Items.Count==2,"Manual import replaced server");
        int calls=0;
        ui.measureLatency=(profile,family,lookup,cancel)=>{Interlocked.Increment(ref calls);return profile.Name=="Second"?12:88;};
        Part<TextBox>("ServerSearch").Text="Second";
        Check(rows.Items.Count==1,"Server filter");
        Click("PingAll");Pump(()=>Part<Button>("SortPing").IsEnabled);
        Check(calls==2,"Check all servers even when filtered");
        Part<TextBox>("ServerSearch").Clear();
        Click("SortPing");
        rows.SelectedIndex=0;
        Click("PickServer");
        Check(Store.Load<Preferences>("settings").Selected==1 && Part<Button>("Servers").Tag.ToString()=="12 мс","Wrong sorted selection");
        Click("Servers");Click("SortPing");rows.SelectedIndex=1;Click("CancelServer");
        Check(Store.Load<Preferences>("settings").Selected==1,"Cancel changed selection");
        ui.measureLatency=(profile,family,lookup,cancel)=>{cancel.WaitHandle.WaitOne(3000);return 123;};
        Click("Servers");Click("PingAll");Click("PingAll");
        Pump(()=>Part<Button>("PingAll").IsEnabled);
        Check(!Part<TextBlock>("PingProgress").Text.Contains("2 / 2"),"Stale results after stop");
        Click("CancelServer");
        ui.measureLatency=(profile,family,lookup,cancel)=>20;
        Click("Servers");Click("PickBest");
        Pump(()=>Part<Grid>("ServerOverlay").Visibility==Visibility.Collapsed);
        Check(Store.Load<Preferences>("settings").Selected==1,"Tie must prefer the saved server");
        ui.measureLatency=(profile,family,lookup,cancel)=>-1;
        Click("Servers");Click("PickBest");Pump(()=>Part<Button>("PickBest").IsEnabled);
        Check(Part<Grid>("ServerOverlay").Visibility==Visibility.Visible &&
            Store.Load<Preferences>("settings").Selected==1 &&
            Part<TextBlock>("PingProgress").Text.Contains("не ответил"),"No reply must not change selection");
        ui.measureLatency=(profile,family,lookup,cancel)=>{cancel.WaitHandle.WaitOne(3000);return profile.Name=="Second"?22:7;};
        Click("PickBest");Click("PingAll");Pump(()=>Part<Button>("PickBest").IsEnabled);
        Check(Store.Load<Preferences>("settings").Selected==1,"Cancelled auto-pick changed selection");
        calls=0;
        ui.measureLatency=(profile,family,lookup,cancel)=>{Interlocked.Increment(ref calls);return profile.Name=="Second"?51:7;};
        Part<TextBox>("ServerSearch").Text="Second";
        Click("PickBest");Pump(()=>Part<Grid>("ServerOverlay").Visibility==Visibility.Collapsed);
        Check(calls==2 && Store.Load<Preferences>("settings").Selected==0 &&
            Part<Button>("Servers").Tag.ToString()=="7 мс","Auto-pick must measure all servers including hidden ones");
        ui.measureLatency=(profile,family,lookup,cancel)=>profile.Name=="Second"?30:-1;
        Click("Servers");Click("PickBest");Pump(()=>Part<Grid>("ServerOverlay").Visibility==Visibility.Collapsed);
        Check(Store.Load<Preferences>("settings").Selected==1,"An unanswered server won the test");
        Console.WriteLine("PASS  Auto-pick by fresh latency, ties, hidden servers, no replies and cancellation");
        ui.measureLatency=ServerLatency.Measure;
        Check(ServerLatency.Measure(new Server("trojan://synthetic@127.0.0.1:443?security=tls"),0,0,CancellationToken.None)<0,"Loopback target accepted");
        var local=new TcpListener(IPAddress.Loopback,0);local.Start();
        try{Check(ServerLatency.Tcp(IPAddress.Loopback,((IPEndPoint)local.LocalEndpoint).Port,CancellationToken.None)>0 && local.Pending(),"TCP timing");}
        finally{local.Stop();}
        Console.WriteLine("PASS  Server search, ping all, sorting, persistence, cancellation and TCP timing");
        Click("Import");Part<PasswordBox>("Secret").Password="vless://invalid";
        Click("Save");Pump(()=>Part<Grid>("Overlay").IsEnabled);
        Check(Part<Grid>("Overlay").Visibility==Visibility.Visible && Store.Load<Preferences>("settings").Links.Length==2,"Invalid import replaced server");
        Click("Cancel");Click("Clear");Click("Back");
        Console.WriteLine("PASS  Masked entry, add, invalid import rollback, server manager");
        Click("CheckProfile");Pump(()=>Part<Button>("CheckProfile").IsEnabled);
        Check(Part<TextBlock>("Note").Text.StartsWith("Ядра приняли"),"Offline engine validation: "+Part<TextBlock>("Note").Text);
        Part<ComboBox>("Policy").SelectedIndex=1;Click("CheckProfile");
        Check(Part<TextBlock>("Note").Text.Contains(".exe"),"Empty app rule");
        Part<ComboBox>("Mode").SelectedIndex=1;
        Check(Store.Load<Preferences>("settings").Mode==3 && Part<StackPanel>("Rules").Visibility==Visibility.Collapsed,"Private mode selected");
        Part<TextBox>("Port").Text="42";Click("CheckProfile");
        Check(Part<TextBlock>("Note").Text.Contains("1024"),"Port validation");
        Console.WriteLine("PASS  Offline engine checks, app-rule validation, private proxy mode");
    }
    static void LaunchOptions(){
        bool enabled=false;
        int changes=0;
        ui.readStartup=()=>enabled;
        ui.writeStartup=value=>{enabled=value;changes++;};
        Click("LaunchOptions");
        Check(!Part<CheckBox>("AutoConnect").IsEnabled,"Logon required");
        Part<CheckBox>("AutoStart").IsChecked=true;
        Click("CancelLaunch");Check(!enabled&&changes==0,"Cancel changed startup");
        Click("LaunchOptions");
        Part<CheckBox>("AutoStart").IsChecked=true;
        Part<CheckBox>("StartHidden").IsChecked=true;
        Part<CheckBox>("AutoConnect").IsChecked=true;
        Part<CheckBox>("TrayMinimize").IsChecked=true;
        Click("SaveLaunch");
        var saved=Store.Load<Preferences>("settings");
        Check(enabled&&changes==1&&saved.ConnectOnLogon&&saved.StartHidden&&saved.MinimizeToTray,"Startup choices");
        Click("LaunchOptions");
        Part<CheckBox>("AutoStart").IsChecked=false;
        Click("SaveLaunch");
        saved=Store.Load<Preferences>("settings");
        Check(!enabled&&changes==2&&!saved.ConnectOnLogon&&!saved.StartHidden&&saved.MinimizeToTray,"Disable startup");
        Click("Network");
        Check(Part<ComboBox>("Fragment").IsEnabled,"Compatible TLS profile");
        Part<ComboBox>("Fragment").SelectedIndex=2;
        Click("NetSave");
        saved=Store.Load<Preferences>("settings");
        Part<RadioButton>("Simple").IsChecked=true;
        saved=Store.Load<Preferences>("settings");
        Check(!saved.Advanced&&saved.Fragment==2,"Simple preserves fragmentation");
        Part<RadioButton>("Advanced").IsChecked=true;
        Check(saved.Fragment==2,"Saved fragment setting");
        var selected=new Server(saved.Links[saved.Selected]);
        Check(Plans.Client(selected,"192.0.2.1",10888,"synthetic",saved).Contains("finalmask"),"Fragment not applied");
        var other=new Server("hy2://synthetic@example.org:443");
        Check(!Plans.Client(other,"192.0.2.1",10888,"synthetic",saved).Contains("finalmask"),"Applied TLS setting to QUIC");
        Click("Network");Click("NetReset");Click("NetSave");
        Check(Store.Load<Preferences>("settings").Fragment==0,"Fragment reset");
        Console.WriteLine("PASS  Sign-in preferences via fake registry, tray and TLS fragmentation");
    }
    static void AppSelection(){
        Part<ComboBox>("Mode").SelectedIndex=0;
        Part<ComboBox>("Policy").SelectedIndex=3;
        Part<TextBox>("Port").Text="10888";
        Check(Part<StackPanel>("AppPanel").Visibility==Visibility.Visible,"No strict list");
        string path=Assembly.GetExecutingAssembly().Location;
        string second=Path.Combine(Path.GetDirectoryName(path),"Another.exe");
        string[] candidates={path,path.ToUpperInvariant(),second,@"\\server\share\fake.exe",@"C:\temp\file.txt",@"C:\Temp\..\fake.exe"};
        var open=typeof(PanelUI).GetMethod("OpenAppPicker",BindingFlags.Instance|BindingFlags.NonPublic);
        open.Invoke(ui,new object[]{candidates});
        var list=Part<ListBox>("PickerList");
        Check(list.Items.Count==2&&!Part<Button>("PickerSave").IsEnabled,"Picker path validation");
        Part<TextBox>("AppFilter").Text="another.EXE";
        Check(((ListBoxItem)list.Items[0]).Visibility==Visibility.Collapsed&&((ListBoxItem)list.Items[1]).Visibility==Visibility.Visible,"Case-insensitive filtering");
        Click("PickerCancel");
        Check(list.Items.Count==0&&Part<TextBox>("AppFilter").Text==""&&Store.Load<Preferences>("settings").Apps.Count==0,"Cancel must forget enumerated paths");
        open.Invoke(ui,new object[]{candidates});
        list.SelectedIndex=0;Click("PickerSave");
        var saved=Store.Load<Preferences>("settings");
        int skipped;Catalog.Restore(saved,out skipped);
        Check(saved.Policy==3&&saved.Apps.Single()==path&&list.Items.Count==0,"Persist only chosen path and strict mode");
        Click("Lang");
        Check(Part<ComboBox>("Policy").SelectedIndex==3&&Part<ComboBox>("Policy").Text.Contains("block others"),"Translated strict rule");
        Click("Lang");Click("CheckProfile");Pump(()=>Part<Button>("CheckProfile").IsEnabled);
        Check(Part<TextBlock>("Note").Text.StartsWith("Ядра приняли"),"Check profile with strict rule");
        Part<ListBox>("Apps").SelectedIndex=0;Click("Remove");
        Check(Store.Load<Preferences>("settings").Apps.Count==0,"Remove executable");
        Click("CheckProfile");
        Check(Part<TextBlock>("Note").Text.Contains(".exe"),"Strict mode without app should wait");
        Part<ComboBox>("Mode").SelectedIndex=1;
        Console.WriteLine("PASS  Open-app picker, search, validation, cancel, strict selection and removal");
    }
    static void Trial(){
        Check(Part<Button>("Probe").IsEnabled && ((string)Part<Button>("Probe").Content).Contains("github.com"),"Inactive probe control");
        foreach(int i in new[]{0,1,2}){
            var original=new Preferences{Mode=1,Policy=3,Family=3,Lookup=2,ProbeTarget=i,Subscription="https://example.org/synthetic"};
            var options=ConnectionProbe.TrialSettings(original,19871);
            Check(options.Mode==3&&options.Port==19871&&options.Lookup==2&&options.Family==3&&options.ProbeTarget==i,"Temporary proxy options");
            Check(original.Mode==1&&options.Subscription==""&&options.Links.Length==0,"Settings isolation");
            var req=ConnectionProbe.Build(options.Port,"test-auth",i);
            Check(req.RequestUri.Host==ConnectionProbe.Host(i)&&req.RequestUri.Scheme=="https"&&req.RequestUri.AbsolutePath=="/","Probe origin");
            Check(req.Proxy.GetProxy(req.RequestUri).Host=="127.0.0.1"&&!req.Proxy.IsBypassed(req.RequestUri),"Proxy binding");
            Check(req.Method=="HEAD"&&!req.AllowAutoRedirect&&req.CookieContainer==null&&req.Credentials==null,"No cookies, credentials or redirects");
        }
        foreach(int bad in new[]{-1,3,200}){
            bool rejected=false;try{ConnectionProbe.Host(bad);}catch(ArgumentOutOfRangeException){rejected=true;}
            Check(rejected,"Unknown test host accepted");
        }
        bool cancelled=false;
        try{ConnectionProbe.Trial(null,null,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"Cancellation before start");
        Console.WriteLine("PASS  Explicit trial request, fixed HTTPS origins, no network settings or profile copies, cancellation");
    }
    // Synthetic session, with only a local blackhole. No system proxy, TUN or public connections.
    static void Credentials(){
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var s=new Session();
        try{
            var x=(Core)typeof(Session).GetField("x",flags).GetValue(s);
            var secret=Guid.NewGuid().ToString("N");
            x.Start(Core.Xray,Plans.Xray(new {protocol="blackhole"},port,secret));x.WaitPort(port);
            typeof(Session).GetField("localPassword",flags).SetValue(s,secret);
            typeof(Session).GetField("passwordVisible",flags).SetValue(s,true);
            typeof(Session).GetField("localPort",flags).SetValue(s,port);
            typeof(PanelUI).GetField("session",flags).SetValue(ui,s);
            typeof(PanelUI).GetMethod("Refresh",flags).Invoke(ui,null);
            Check(Part<Border>("Credentials").Visibility==Visibility.Visible,"Credentials missing");
            var probe=s.PrepareProbe();
            Check(probe.Proxy.GetProxy(probe.RequestUri).Port==port && !probe.Proxy.IsBypassed(probe.RequestUri),"Proxy bypass");
            Check(probe.Method=="HEAD" && !probe.AllowAutoRedirect && probe.Credentials==null && probe.CookieContainer==null,"Probe privacy");
            Check(probe.RequestUri.OriginalString=="https://github.com/" && probe.Proxy.Credentials.GetCredential(probe.RequestUri,"Basic").Password==secret,"Probe auth");
            Click("ShowPass");Check(Part<TextBox>("SessionPass").Text==secret,"Reveal password");
            typeof(PanelUI).GetField("hideAt",flags).SetValue(ui,DateTime.MinValue);
            typeof(PanelUI).GetMethod("WatchSession",flags).Invoke(ui,null);
            Check(Part<TextBox>("SessionPass").Text.Length==0,"Password exposure timeout");
            Click("ShowPass");Click("Connect");
            Check(Part<TextBox>("SessionPass").Text.Length==0 && s.LocalPassword=="","Password not cleared");
            Check(Part<Button>("Probe").Visibility==Visibility.Visible && Part<Button>("Probe").IsEnabled && Part<Border>("Credentials").Visibility==Visibility.Collapsed,"Disconnected test control state");
        }finally{s.Dispose();}
        Console.WriteLine("PASS  Session password visibility, expiry, disconnect and explicit proxy-only probe");
    }
    static System.Windows.Forms.NotifyIcon Tray(){
        return (System.Windows.Forms.NotifyIcon)typeof(PanelUI).GetField("tray",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(ui);
    }
    static void CloseToTray(bool disconnect){
        if(ui!=null)ui.W.Close();
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var pref=new Preferences{Mode=3,MinimizeToTray=false};
        if(disconnect){
            pref.Links=new[]{"trojan://synthetic@unused.example.org:443?security=tls",
                "trojan://synthetic@selected.example.org:"+port+"?security=tls"};
            pref.Selected=1;
        }
        ui=new PanelUI(pref);
        bool closed=false;
        ui.W.Closed+=(o,e)=>closed=true;
        ui.W.Opacity=0;ui.W.ShowInTaskbar=false;ui.W.ShowActivated=false;
        ui.W.Show();
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        using(var session=new Session()){
            var x=(Core)typeof(Session).GetField("x",flags).GetValue(session);
            x.Start(Core.Xray,Plans.Xray(new {protocol="blackhole"},port,"synthetic"));x.WaitPort(port);
            typeof(Session).GetField("localPort",flags).SetValue(session,port);
            typeof(Session).GetProperty("RemoteAddress",flags).SetValue(session,IPAddress.Loopback);
            typeof(PanelUI).GetField("session",flags).SetValue(ui,session);
            typeof(PanelUI).GetMethod("Refresh",flags).Invoke(ui,null);
            ui.W.Close();
            Pump(()=>closed||!ui.W.IsVisible);
            Check(!closed&&Tray()!=null&&Tray().Visible&&x.Alive&&x.OwnsListener(port),"Close must preserve the session and tray");
            Check(Tray().ContextMenuStrip.Items["Ping"].Enabled==disconnect,"Ping requires a profile");
            Tray().ContextMenuStrip.Items["Open"].PerformClick();
            Check(ui.W.IsVisible&&Tray()==null&&x.Alive,"Open must restore the session");
            ui.W.Close();Pump(()=>!ui.W.IsVisible);
            if(disconnect)TrayCommands(x,pref);
            Tray().ContextMenuStrip.Items["Exit"].PerformClick();
            Pump(()=>closed);
            Check(Tray()==null&&!x.Alive,"Exit must dispose the tray icon and stop the session");
        }
        ui=null;
        Console.WriteLine(disconnect?"PASS  Tray ping, disconnect, errors and cancellation":"PASS  Close to tray, reopen with live proxy, close again and exit");
    }
    static void TrayCommands(Core core,Preferences pref){
        Tray().Visible=false; // Do not display test notifications to the desktop user.
        var items=Tray().ContextMenuStrip.Items;
        var ping=items["Ping"];
        var stop=items["Disconnect"];
        Check(stop.Enabled && stop.Text=="Отключить" && ping.Text=="Проверить пинг","Tray actions");
        ui.measureLatency=(server,f,l,c)=>-1;
        ping.PerformClick();
        Pump(()=>ping.Enabled);
        Check(ping.Text.EndsWith(" мс") && Tray().Text.EndsWith(" мс") && core.Alive && pref.Selected==1,
            "Active ping must use session IP, keep the session and selected profile");
        stop.PerformClick();
        Check(!stop.Enabled && !core.Alive && !ui.W.IsVisible && Tray().Text.Contains("Отключено"),"Disconnect should leave tray ready");
        int calls=0;
        ui.measureLatency=(server,f,l,c)=>{Interlocked.Increment(ref calls);return server.Host=="selected.example.org"?27:99;};
        ping.PerformClick();
        Pump(()=>ping.Enabled);
        Check(calls==1&&ping.Text.EndsWith("27 мс")&&Part<Button>("Servers").Tag.ToString()=="27 мс","Disconnected ping target and cache");
        ui.measureLatency=(server,f,l,c)=>{throw new SocketException();};
        ping.PerformClick();Pump(()=>ping.Enabled);
        Check(ping.Text.EndsWith("Нет ответа"),"Ping failure must not retain old result");
        int started=0,cancelled=0;
        ui.measureLatency=(server,f,l,c)=>{
            Interlocked.Increment(ref started);
            if(c.WaitHandle.WaitOne(6000))Interlocked.Increment(ref cancelled);
            return 500;
        };
        ping.PerformClick();Pump(()=>started>0);
        Check(!ping.Enabled&&ping.Text.EndsWith("…"),"Running ping should not allow a second request");
        items["Open"].PerformClick();Pump(()=>cancelled>0);
        Check(ui.W.IsVisible&&Tray()==null&&Part<Button>("Servers").Tag.ToString()=="Нет ответа","Restoring cancels the tray ping");
        ui.W.Close();Pump(()=>!ui.W.IsVisible);
    }
    static void ExitDuringCheck(){
        ui=new PanelUI(new Preferences{English=true,Advanced=true,Mode=3,Links=new[]{"trojan://synthetic@example.org:443?security=tls"}});
        ui.W.Opacity=0;ui.W.ShowInTaskbar=false;ui.W.ShowActivated=false;
        bool closed=false;
        ui.W.Closed+=(o,e)=>closed=true;
        ui.W.Show();
        Click("CheckProfile");
        ui.W.Close();
        Pump(()=>!ui.W.IsVisible);
        Check(Tray()!=null&&Tray().ContextMenuStrip.Items["Exit"].Text=="Exit","Missing Exit during check");
        Check(Tray().ContextMenuStrip.Items["Ping"].Text=="Check ping"&&Tray().ContextMenuStrip.Items["Disconnect"].Text=="Disconnect","English tray menu");
        Tray().ContextMenuStrip.Items["Exit"].PerformClick();
        Pump(()=>closed);
        Check(Tray()==null,"Tray survived deferred exit");
        ui=null;
        Console.WriteLine("PASS  Exit from the tray during offline profile validation");
    }
    [STAThread] public static int Main(){
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        Store.Folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ui-data",Guid.NewGuid().ToString("N"));
        try{
            ui=new PanelUI(new Preferences());
            Settings();Import();LaunchOptions();AppSelection();Trial();Credentials();CloseToTray(false);CloseToTray(true);ExitDuringCheck();
            return 0;
        }catch(Exception e){Console.WriteLine("FAIL  "+e);return 1;}
        finally{
            if(ui!=null){ui.EndSession();ui.W.Close();}
            string path=Store.FileOf("settings");
            if(File.Exists(path))File.Delete(path);
            if(Directory.Exists(Store.Folder)&&Directory.GetFileSystemEntries(Store.Folder).Length==0)Directory.Delete(Store.Folder,false);
        }
    }
}
}
