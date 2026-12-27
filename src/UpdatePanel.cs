using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace J0Vpn {
internal sealed class UpdatePrompt : Window {
    internal UpdatePrompt(Window owner,Version version,bool english){
        Owner=owner;
        Title=english?"J0Vpn update":"Обновление J0Vpn";
        Width=480;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
        string number=version.ToString(3);
        var message=new TextBlock{
            Text=english?
                "J0Vpn "+number+" is available.\n\nDownload and install it now? Downloading starts only after you select Update. An active VPN connection will stay connected; installation will wait until you disconnect.":
                "Доступна новая версия J0Vpn "+number+".\n\nСкачать и установить её сейчас? Загрузка начнётся только после нажатия «Обновить». Активное VPN-соединение не будет разорвано; установка начнётся после отключения.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(22,22,22,18),FontSize=14
        };
        var accept=new Button{Name="AcceptUpdate",Content=english?"Update":"Обновить",MinWidth=110,Height=34,Margin=new Thickness(0,0,8,0)};
        var later=new Button{Name="PostponeUpdate",Content=english?"Later":"Позже",MinWidth=110,Height=34,IsDefault=true,IsCancel=true};
        accept.Click+=(o,e)=>DialogResult=true;
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(22,0,22,20)};
        buttons.Children.Add(accept);buttons.Children.Add(later);
        var layout=new StackPanel();layout.Children.Add(message);layout.Children.Add(buttons);Content=layout;
        Loaded+=(o,e)=>later.Focus();
    }
    internal static bool Show(Window owner,Version version,bool english){
        return new UpdatePrompt(owner,version,english).ShowDialog()==true;
    }
}

public partial class PanelUI {
    enum UpdateState { None, Checking, Current, Unavailable, Available, Postponed, Downloading, Waiting, Installing, Failed }
    internal delegate UpdateFeed UpdateCheck(Version current,out bool upToDate);
    internal UpdateCheck updateCheck=UpdateFeed.Check;
    internal Func<UpdateFeed,byte[]> updateDownload=feed=>feed.Download();
    internal Func<Window,Version,bool,bool> updatePrompt=UpdatePrompt.Show;
    UpdateState updateState;
    UpdateFeed pendingUpdate;
    byte[] pendingFile;
    string updateVersion;
    bool startedAtLogon;

    void UpdateLanguage(){
        string label="";
        switch(updateState){
        case UpdateState.Checking: label=T("Проверяем обновления на GitHub…","Checking GitHub for updates…");break;
        case UpdateState.Current: label=T("Установлена последняя версия.","J0Vpn is up to date.");break;
        case UpdateState.Unavailable: label=T("Не удалось проверить обновления на GitHub.","Could not check GitHub for updates.");break;
        case UpdateState.Available: label=T("Доступна версия "+updateVersion+". Ожидается подтверждение обновления.","Version "+updateVersion+" is available. Waiting for update confirmation.");break;
        case UpdateState.Postponed: label=T("Обновление до версии "+updateVersion+" отложено до следующего запуска.","Update to version "+updateVersion+" postponed until next launch.");break;
        case UpdateState.Downloading: label=T("Загружаем обновление…","Downloading an update…");break;
        case UpdateState.Waiting: label=T("Обновление установится после отключения и закрытия настроек.","Update pending. Disconnect and close settings to install.");break;
        case UpdateState.Installing: label=T("Устанавливаем обновление…","Installing an update…");break;
        case UpdateState.Failed: label=T("Обновление не установлено. Повторим при следующем запуске.","Update failed. Will retry at next launch.");break;
        }
        L("UpdateStatus").Text=label;
    }
    void UpdateMessage(UpdateState value){
        updateState=value;
        UpdateLanguage();
    }
    internal async void CheckForUpdates(bool atLogon){
        if(updateState!=UpdateState.None || exiting)return;
        startedAtLogon=atLogon;
        UpdateMessage(UpdateState.Checking);
        try{
            bool current=false;
            var feed=await Task.Run(()=>{bool upToDate;var result=updateCheck(typeof(App).Assembly.GetName().Version,out upToDate);current=upToDate;return result;});
            if(exiting)return;
            if(feed==null){
                UpdateMessage(current?UpdateState.Current:UpdateState.Unavailable);
                return;
            }
            updateVersion=feed.Version.ToString(3);
            UpdateMessage(UpdateState.Available);
            if(tray!=null)RestoreFromTray();
            if(exiting)return;
            if(W.WindowState==WindowState.Minimized)W.WindowState=WindowState.Normal;
            W.Activate();
            if(!updatePrompt(W,feed.Version,p.English)){
                if(!exiting)UpdateMessage(UpdateState.Postponed);
                return;
            }
            if(exiting)return;
            UpdateMessage(UpdateState.Downloading);
            var file=await Task.Run(()=>updateDownload(feed));
            if(exiting)return;
            if(file==null){UpdateMessage(UpdateState.Failed);return;}
            pendingFile=file;
            pendingUpdate=feed;
            UpdateMessage(UpdateState.Waiting);
            TryInstallUpdate();
        }catch(Exception){if(!exiting)UpdateMessage(UpdateState.Failed);}
    }
    // Called on the UI thread after download and by the existing one-second timer.
    // Do not discard an edit, interrupt an active session or trigger a new auto-connect after disconnect.
    bool CanInstallUpdate(){
        return !exiting && !busy && session==null && pingBatch==null && trayPing==null &&
            Get<Grid>("Body").IsEnabled && !X("Port").IsKeyboardFocusWithin &&
            X("Port").Text==p.Port.ToString();
    }
    async void TryInstallUpdate(){
        if(pendingUpdate==null || !CanInstallUpdate())return;
        var feed=pendingUpdate;var file=pendingFile;
        pendingUpdate=null;pendingFile=null;
        busy=true;W.IsEnabled=false;RefreshTray();
        UpdateMessage(UpdateState.Installing);
        Say(L("UpdateStatus").Text);
        bool auto=startedAtLogon && !p.ConnectOnLogon && tray!=null;
        bool launched=false;
        try{launched=await Task.Run(()=>UpdateInstall.Begin(file,feed.Manifest,auto));}
        catch(Exception){launched=false;}
        busy=false;
        if(launched||exiting){exiting=true;W.Close();return;}
        W.IsEnabled=true;RefreshTray();
        UpdateMessage(UpdateState.Failed);
        Say(L("UpdateStatus").Text);
    }
}
}
