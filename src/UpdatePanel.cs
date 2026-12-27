using System;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace J0Vpn {
public partial class PanelUI {
    enum UpdateState { None, Checking, Current, Unavailable, Downloading, Waiting, Installing, Failed }
    UpdateState updateState;
    UpdateFeed pendingUpdate;
    byte[] pendingFile;
    bool startedAtLogon;

    void UpdateLanguage(){
        string label="";
        switch(updateState){
        case UpdateState.Checking: label=T("Проверяем обновления на GitHub…","Checking GitHub for updates…");break;
        case UpdateState.Current: label=T("Установлена последняя версия.","J0Vpn is up to date.");break;
        case UpdateState.Unavailable: label=T("Не удалось проверить обновления на GitHub.","Could not check GitHub for updates.");break;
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
            var feed=await Task.Run(()=>UpdateFeed.Check(typeof(App).Assembly.GetName().Version,out current));
            if(exiting)return;
            if(feed==null){
                UpdateMessage(current?UpdateState.Current:UpdateState.Unavailable);
                return;
            }
            UpdateMessage(UpdateState.Downloading);
            var file=await Task.Run(()=>feed.Download());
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
