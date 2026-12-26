using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

namespace J0Vpn {
// Look only at visible top-level windows on the current desktop on explicit request.
// No window titles, command lines or background history. Save only confirmed paths.
internal static class ApplicationPaths {
    delegate bool WindowVisitor(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor,IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref int length);

    internal static bool Supported(string path){
        if(String.IsNullOrEmpty(path)||path.Length>1024||path.Length<7||path[1]!=':'||path[2]!='\\'||
            !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||path.IndexOf(':',2)>=0||
            path.IndexOfAny(new[]{'/','*','?','"','<','>','|'})>=0||
            path.Any(c=>char.IsControl(c)||(c>=0x202a&&c<=0x202e)||(c>=0x2066&&c<=0x2069)))return false;
        try{
            if(!String.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))return false;
            DriveType drive=new DriveInfo(Path.GetPathRoot(path)).DriveType;
            return drive==DriveType.Fixed||drive==DriveType.Removable;
        }catch(ArgumentException){return false;}
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
        catch(NotSupportedException){return false;}
    }
    internal static string[] Visible(){
        var ids=new HashSet<uint>();
        uint self=GetCurrentProcessId();
        EnumWindows(delegate(IntPtr hwnd,IntPtr data){
            if(IsWindowVisible(hwnd)){
                uint pid;
                if(GetWindowThreadProcessId(hwnd,out pid)!=0&&pid!=0&&pid!=self)ids.Add(pid);
            }
            return true;
        },IntPtr.Zero);
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(uint pid in ids){
            // PROCESS_QUERY_LIMITED_INFORMATION
            using(var h=OpenProcess(0x1000,false,pid)){
                if(h.IsInvalid)continue;
                int size=1025;
                var text=new StringBuilder(size);
                if(!QueryFullProcessImageName(h,0,text,ref size))continue;
                string path=text.ToString();
                if(Supported(path))paths.Add(path);
            }
        }
        return paths.OrderBy(x=>Path.GetFileName(x),StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public partial class PanelUI {
    void BindAppPicker(){
        var list=Get<ListBox>("PickerList");
        Get<ListBox>("Apps").SelectionChanged+=(o,e)=>B("Remove").IsEnabled=Get<ListBox>("Apps").SelectedItems.Count>0;
        On("RunningApps",()=>{
            if(busy||session!=null||p.Mode!=0||p.Policy==0)return;
            OpenAppPicker(ApplicationPaths.Visible());
        });
        On("PickerCancel",CloseAppPicker);
        On("PickerSave",()=>{
            var chosen=list.SelectedItems.Cast<ListBoxItem>().Select(row=>(string)row.Tag).ToArray();
            if(chosen.Length==0||chosen.Length+p.Apps.Count>100)return;
            CloseAppPicker();
            AddAppPaths(chosen);
        });
        X("AppFilter").TextChanged+=(o,e)=>FilterApps();
        list.SelectionChanged+=(o,e)=>UpdatePickerCount();
    }
    void PickerLanguage(){
        Set("RunningApps","Из запущенных","Open apps");
        Set("PickerTitle","Запущенные приложения","Open applications");
        Set("PickerHint","Показаны программы с открытым окном, которых ещё нет в списке. Вспомогательные процессы можно добавить через «Файл .exe».",
            "Apps with an open window that are not on your list. Use .exe file to add other processes.");
        Set("PickerSearch","Поиск по названию или пути","Search by name or path");
        Set("PickerNone","Подходящих приложений нет","No matching apps");
        Set("PickerCancel","Отмена","Cancel");
        Set("PickerSave","Добавить","Add");
    }
    void OpenAppPicker(IEnumerable<string> paths){
        var list=Get<ListBox>("PickerList");
        list.Items.Clear();
        foreach(string path in paths.Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!ApplicationPaths.Supported(path)||p.Apps.Contains(path,StringComparer.OrdinalIgnoreCase))continue;
            var content=new StackPanel();
            content.Children.Add(new TextBlock{Text=Path.GetFileName(path),FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});
            content.Children.Add(new TextBlock{Text=Path.GetDirectoryName(path),FontSize=12,Foreground=Brushes.Silver,TextTrimming=TextTrimming.CharacterEllipsis});
            list.Items.Add(new ListBoxItem{Tag=path,Content=content,ToolTip=path,Padding=new Thickness(10,6,10,6)});
        }
        Show("PickerOverlay",true);
        Get<Grid>("Body").IsEnabled=false;
        FilterApps();
        X("AppFilter").Focus();
    }
    void FilterApps(){
        string term=X("AppFilter").Text.Trim();
        int count=0;
        foreach(ListBoxItem row in Get<ListBox>("PickerList").Items){
            bool match=((string)row.Tag).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0;
            row.Visibility=match?Visibility.Visible:Visibility.Collapsed;
            if(match)count++;
        }
        Show("PickerNone",count==0);
        UpdatePickerCount();
    }
    void UpdatePickerCount(){
        int n=Get<ListBox>("PickerList").SelectedItems.Count;
        int available=Math.Max(0,100-p.Apps.Count);
        B("PickerSave").IsEnabled=n>0&&n<=available;
        L("PickerCount").Text=n>available?T("Можно добавить до ","Add up to ")+available:T("Выбрано — ","Selected — ")+n;
    }
    void CloseAppPicker(){
        Show("PickerOverlay",false);
        Get<Grid>("Body").IsEnabled=true;
        Get<ListBox>("PickerList").Items.Clear();
        X("AppFilter").Clear();
        B("RunningApps").Focus();
    }
    void AddAppPaths(IEnumerable<string> paths){
        var next=Codec.Read<Preferences>(Codec.Write(p));
        int skipped=0;
        foreach(var path in paths){
            if(!ApplicationPaths.Supported(path)||!File.Exists(path)){skipped++;continue;}
            if(next.Apps.Contains(path,StringComparer.OrdinalIgnoreCase))continue;
            if(next.Apps.Count>=100){skipped++;continue;}
            next.Apps.Add(path);
        }
        Store.Save("settings",next);
        p=next;Refresh();Hint();
        if(skipped!=0)Say(T("Пропущено — ","Skipped — ")+skipped+
            T(". Выберите до 100 доступных .exe на локальном диске.",". Choose up to 100 accessible .exe files on a local drive."));
    }
}
}
