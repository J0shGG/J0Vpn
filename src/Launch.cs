using System;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace J0Vpn {
public partial class PanelUI {
    Forms.NotifyIcon tray;
    internal Func<bool> readStartup=Startup.IsEnabled;
    internal Action<bool> writeStartup=Startup.SetEnabled;
    CheckBox Option(string name){return Get<CheckBox>(name);}
    void LaunchLanguage(){
        Set("LaunchOptions","Запуск","Startup");
        Set("LaunchTitle","Запуск и сворачивание","Startup and tray");
        Option("AutoStart").Content=T("Запускать при входе в Windows","Start at Windows sign-in");
        Option("StartHidden").Content=T("Запускать в трее","Start in the system tray");
        Option("AutoConnect").Content=T("Подключаться к выбранному серверу","Connect to the selected server");
        Option("TrayMinimize").Content=T("Сворачивать в трей","Minimize to the system tray");
        Set("LaunchHint","Настройка действует только для этой учётной записи Windows.","Applies only to this Windows account.");
        Set("AutoConnectHint","Автоподключение использует последний выбранный режим. Для VPN потребуется подтвердить запрос Windows.","Auto-connect uses the last selected mode. Windows will ask for approval in VPN mode.");
        Set("TrayHint","Нажмите значок J0Vpn в трее, чтобы открыть окно. Закрытие окна завершает сеанс.","Click the J0Vpn tray icon to restore the window. Closing the window ends the session.");
        Set("SaveLaunch","Сохранить","Save");Set("CancelLaunch","Отмена","Cancel");
    }
    void LaunchState(){
        bool enabled=Option("AutoStart").IsChecked==true;
        Option("StartHidden").IsEnabled=enabled;
        Option("AutoConnect").IsEnabled=enabled&&servers.Count>0;
        if(!enabled)Option("StartHidden").IsChecked=false;
        if(!Option("AutoConnect").IsEnabled)Option("AutoConnect").IsChecked=false;
    }
    void BindLaunch(bool atLogon){
        bool original=false;
        On("LaunchOptions",()=>{
            original=readStartup();
            Option("AutoStart").IsChecked=original;
            Option("StartHidden").IsChecked=p.StartHidden;
            Option("AutoConnect").IsChecked=p.ConnectOnLogon;
            Option("TrayMinimize").IsChecked=p.MinimizeToTray;
            LaunchState();
            Get<Grid>("Body").IsEnabled=false;Show("LaunchOverlay",true);
            Option("AutoStart").Focus();
        });
        Option("AutoStart").Checked+=(o,e)=>LaunchState();
        Option("AutoStart").Unchecked+=(o,e)=>LaunchState();
        On("CancelLaunch",CloseLaunch);
        On("SaveLaunch",()=>{
            bool enable=Option("AutoStart").IsChecked==true;
            var next=Codec.Read<Preferences>(Codec.Write(p));
            next.StartHidden=enable&&Option("StartHidden").IsChecked==true;
            next.ConnectOnLogon=enable&&servers.Count>0&&Option("AutoConnect").IsChecked==true;
            next.MinimizeToTray=Option("TrayMinimize").IsChecked==true;
            Store.Save("settings",next);
            try{if(enable!=original)writeStartup(enable);}
            catch{Persist();throw;}
            p=next;CloseLaunch();
            Say(T("Настройки запуска сохранены.","Startup options saved."));
        });
        W.StateChanged+=(o,e)=>{
            if(W.WindowState==WindowState.Minimized&&p.MinimizeToTray)MinimizeToTray();
        };
        W.Closed+=(o,e)=>DisposeTray();
        if(atLogon)W.Loaded+=(o,e)=>{
            if(p.ConnectOnLogon){
                int port;
                if(servers.Count==0||!Ready(out port))return;
                Toggle();
            }
            if(p.StartHidden)MinimizeToTray();
        };
    }
    void CloseLaunch(){
        Show("LaunchOverlay",false);Get<Grid>("Body").IsEnabled=true;
        B("LaunchOptions").Focus();
    }
    void MinimizeToTray(){
        if(tray!=null)return;
        HidePassword();
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add(T("Открыть","Open"),null,(o,e)=>RestoreFromTray());
        menu.Items.Add(T("Выйти","Exit"),null,(o,e)=>{RestoreFromTray();W.Close();});
        tray=new Forms.NotifyIcon{
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location),
            Text="J0Vpn · "+L("State").Text,ContextMenuStrip=menu
        };
        tray.MouseClick+=(o,e)=>{if(e.Button==Forms.MouseButtons.Left)RestoreFromTray();};
        tray.Visible=true;
        W.Hide();
    }
    void DisposeTray(){
        if(tray==null)return;
        tray.Visible=false;
        tray.ContextMenuStrip.Dispose();
        tray.Icon.Dispose();
        tray.Dispose();tray=null;
    }
    void RestoreFromTray(){
        if(tray==null)return;
        DisposeTray();W.Show();W.WindowState=WindowState.Normal;W.Activate();
    }
}
}
