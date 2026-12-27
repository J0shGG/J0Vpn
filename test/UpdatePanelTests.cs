using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace J0Vpn {
// Test doubles keep the suite offline and isolate UpdatePanel from the client.
class App { }
class Preferences {
    internal bool English;
    internal bool ConnectOnLogon=false;
    internal int Port=1080;
}
internal sealed class UpdateFeed {
    internal readonly Version Version;
    internal readonly byte[] Manifest;
    internal UpdateFeed(Version version,byte[] manifest){Version=version;Manifest=manifest;}
    internal static UpdateFeed Check(Version current,out bool upToDate){throw new InvalidOperationException("Unexpected network check");}
    internal byte[] Download(){throw new InvalidOperationException("Unexpected network download");}
}
internal static class UpdateInstall {
    internal static int Calls;
    internal static byte[] File;
    internal static byte[] Manifest;
    internal static bool Result;
    internal static void Reset(){Calls=0;File=null;Manifest=null;Result=false;}
    internal static bool Begin(byte[] file,byte[] manifest,bool atLogon){
        Calls++;File=file;Manifest=manifest;return Result;
    }
}
public partial class PanelUI {
    public Window W;
    internal Preferences p;
    internal object session=null,pingBatch=null,trayPing=null,tray=null;
    internal bool exiting,busy;
    internal int restoreCalls;
    internal string State {get{return updateState.ToString();}}
    internal string Status {get{return L("UpdateStatus").Text;}}
    internal bool HasPendingUpdate {get{return pendingUpdate!=null;}}
    internal bool English {get{return p.English;}set{p.English=value;}}
    internal void RefreshUpdateLanguage(){UpdateLanguage();}
    internal void InstallPendingUpdate(){TryInstallUpdate();}
    internal PanelUI(bool english){
        p=new Preferences{English=english};
        W=new Window();
        NameScope.SetNameScope(W,new NameScope());
        var body=new Grid();
        var status=new TextBlock();
        var note=new TextBlock();
        var port=new TextBox{Text=p.Port.ToString()};
        body.Children.Add(status);body.Children.Add(note);body.Children.Add(port);
        W.Content=body;
        W.RegisterName("Body",body);W.RegisterName("UpdateStatus",status);
        W.RegisterName("Note",note);W.RegisterName("Port",port);
        UpdateLanguage();
    }
    string T(string ru,string en){return p.English?en:ru;}
    TItem Get<TItem>(string name) where TItem:class{return W.FindName(name) as TItem;}
    TextBlock L(string name){return Get<TextBlock>(name);}
    TextBox X(string name){return Get<TextBox>(name);}
    void Say(string text){L("Note").Text=text;}
    void RefreshTray(){ }
    void RestoreFromTray(){
        restoreCalls++;tray=null;
        if(W.WindowState==WindowState.Minimized)W.WindowState=WindowState.Normal;
    }
}

public static class UpdatePanelTests {
    static int checks;
    static void Check(bool condition,string message){
        if(!condition)throw new Exception(message);
        checks++;
    }
    static void WaitFor(Func<bool> condition,string message){
        var limit=DateTime.UtcNow.AddSeconds(5);
        while(!condition()){
            if(DateTime.UtcNow>limit)throw new Exception("Timeout: "+message);
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));
            Thread.Sleep(10);
        }
    }
    static UpdateFeed Feed(){return new UpdateFeed(new Version(1,2,4,0),new byte[]{9,8,7});}
    static void CheckDialog(bool english){
        var ui=new PanelUI(english);
        ui.W.Show();
        var prompt=new UpdatePrompt(ui.W,new Version(1,2,4,0),english);
        var buttons=new List<Button>();
        var texts=new List<TextBlock>();
        Walk(prompt,buttons,texts);
        Check(buttons.Count==2,"Two update choices");
        Check(texts.Count==1 && texts[0].Text.Contains("1.2.4"),"Dialog contains new version");
        Check(buttons[0].Name=="AcceptUpdate" && buttons[1].Name=="PostponeUpdate","Stable dialog button names");
        Check((string)buttons[0].Content==(english?"Update":"Обновить"),"Localized accept button");
        Check((string)buttons[1].Content==(english?"Later":"Позже"),"Localized postpone button");
        Check(!buttons[0].IsDefault && buttons[1].IsDefault && buttons[1].IsCancel,"Postpone is safe default and cancel");
        Check(prompt.Owner==ui.W,"Dialog is owned by client window");
        Check(texts[0].Text.IndexOf(english?"only after":"только после",StringComparison.OrdinalIgnoreCase)>=0,"Dialog explains consent boundary");
        prompt.Close();ui.W.Close();
    }
    static void Walk(DependencyObject node,List<Button> buttons,List<TextBlock> texts){
        var button=node as Button;if(button!=null)buttons.Add(button);
        var text=node as TextBlock;if(text!=null)texts.Add(text);
        foreach(object child in LogicalTreeHelper.GetChildren(node)){
            var dependency=child as DependencyObject;
            if(dependency!=null)Walk(dependency,buttons,texts);
        }
    }
    static void DeclineDoesNotDownload(){
        var ui=new PanelUI(false);var feed=Feed();
        int checksMade=0,prompts=0,downloads=0;
        bool available=false,noDownloadAtPrompt=false,restored=false,rightOwner=false,rightVersion=false;
        ui.tray=new object();ui.W.WindowState=WindowState.Minimized;
        ui.updateCheck=delegate(Version current,out bool upToDate){upToDate=false;checksMade++;return feed;};
        ui.updateDownload=delegate(UpdateFeed update){downloads++;return new byte[]{1};};
        ui.updatePrompt=delegate(Window owner,Version version,bool english){
            prompts++;available=ui.State=="Available" && ui.Status.Contains("1.2.4");
            noDownloadAtPrompt=downloads==0;restored=ui.restoreCalls==1 && ui.tray==null && ui.W.WindowState==WindowState.Normal;
            rightOwner=owner==ui.W;rightVersion=version==feed.Version && !english;
            return false;
        };
        ui.CheckForUpdates(false);
        WaitFor(()=>ui.State=="Postponed","declined update");
        Check(checksMade==1 && prompts==1 && downloads==0,"Decline checks and prompts without downloading EXE");
        Check(available && noDownloadAtPrompt,"Available status precedes consent and download");
        Check(restored && rightOwner && rightVersion,"Tray window restored and Russian prompt receives version");
        Check(!ui.HasPendingUpdate && UpdateInstall.Calls==0,"Decline leaves nothing staged for installation");
        Check(ui.Status.Contains("отложено") && ui.Status.Contains("следующего запуска"),"Russian postponed status");
        ui.English=true;ui.RefreshUpdateLanguage();
        Check(ui.Status.Contains("postponed") && ui.Status.Contains("next launch") && ui.Status.Contains("1.2.4"),"English postponed status");
        ui.CheckForUpdates(false);
        Check(checksMade==1 && prompts==1 && downloads==0,"Same launch does not repeatedly prompt");

        // A fresh client represents the next launch: refusal is not persisted as a skip.
        var next=new PanelUI(true);int nextChecks=0,nextPrompts=0;
        next.updateCheck=delegate(Version current,out bool upToDate){upToDate=false;nextChecks++;return feed;};
        next.updateDownload=delegate(UpdateFeed update){downloads++;return new byte[]{1};};
        next.updatePrompt=delegate(Window owner,Version version,bool english){nextPrompts++;return false;};
        next.CheckForUpdates(false);
        WaitFor(()=>next.State=="Postponed","next launch prompt");
        Check(nextChecks==1 && nextPrompts==1 && downloads==0,"Next launch checks and offers update again");
    }
    static void ConsentKeepsVpnUntilDisconnect(){
        UpdateInstall.Reset();
        var ui=new PanelUI(true);var feed=Feed();var active=new object();var file=new byte[]{1,2,3};
        int prompts=0,downloads=0;bool noDownloadAtPrompt=false,availableInEnglish=false;
        ui.session=active;
        ui.updateCheck=delegate(Version current,out bool upToDate){upToDate=false;return feed;};
        ui.updateDownload=delegate(UpdateFeed update){Check(update==feed,"Selected feed is downloaded");downloads++;return file;};
        ui.updatePrompt=delegate(Window owner,Version version,bool english){
            prompts++;noDownloadAtPrompt=downloads==0;
            availableInEnglish=english && ui.Status.Contains("available") && ui.Status.Contains("1.2.4");
            return true;
        };
        ui.CheckForUpdates(true);
        WaitFor(()=>ui.State=="Waiting","accepted update waits for VPN");
        Check(prompts==1 && downloads==1 && noDownloadAtPrompt && availableInEnglish,"Consent starts one download after English available state");
        Check(Object.ReferenceEquals(active,ui.session),"Active VPN session is untouched");
        Check(ui.HasPendingUpdate && UpdateInstall.Calls==0,"Downloaded update waits without installation while VPN is active");
        ui.session=null;
        ui.InstallPendingUpdate();
        WaitFor(()=>ui.State=="Failed","simulated installer handoff failure");
        Check(UpdateInstall.Calls==1,"Existing installer handoff is used after disconnect");
        Check(Object.ReferenceEquals(file,UpdateInstall.File) && Object.ReferenceEquals(feed.Manifest,UpdateInstall.Manifest),"Verified download and signed manifest reach installer");
        Check(!ui.HasPendingUpdate && ui.W.IsEnabled,"Failed handoff leaves client usable");
    }
    static void CurrentUnavailableAndDownloadFailure(){
        UpdateInstall.Reset();
        int prompts=0,downloads=0;
        var current=new PanelUI(false);
        current.updateCheck=delegate(Version version,out bool upToDate){upToDate=true;return null;};
        current.updatePrompt=delegate(Window owner,Version version,bool english){prompts++;return false;};
        current.updateDownload=delegate(UpdateFeed update){downloads++;return null;};
        current.CheckForUpdates(false);
        WaitFor(()=>current.State=="Current","current version");

        var unavailable=new PanelUI(false);
        unavailable.updateCheck=delegate(Version version,out bool upToDate){upToDate=false;return null;};
        unavailable.updatePrompt=current.updatePrompt;unavailable.updateDownload=current.updateDownload;
        unavailable.CheckForUpdates(false);
        WaitFor(()=>unavailable.State=="Unavailable","unavailable feed");
        Check(prompts==0 && downloads==0,"No prompt or download without a newer version");

        var failed=new PanelUI(false);var feed=Feed();
        failed.updateCheck=delegate(Version version,out bool upToDate){upToDate=false;return feed;};
        failed.updatePrompt=delegate(Window owner,Version version,bool english){return true;};
        failed.updateDownload=delegate(UpdateFeed update){downloads++;return null;};
        failed.CheckForUpdates(false);
        WaitFor(()=>failed.State=="Failed","failed verified download");
        Check(downloads==1 && !failed.HasPendingUpdate && UpdateInstall.Calls==0,"Rejected download is never installed");
    }
    [STAThread]
    public static int Main(){
        try{
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            UpdateInstall.Reset();
            CheckDialog(false);CheckDialog(true);
            DeclineDoesNotDownload();
            ConsentKeepsVpnUntilDisconnect();
            CurrentUnavailableAndDownloadFailure();
            Console.WriteLine("PASS  "+checks+" UpdatePanel consent checks");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
}
