using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace J0Vpn {
internal static class Startup {
    const string KeyName=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Entry="J0Vpn";
    const string Suffix="\" --startup";
    // Leave room for the terminating NUL in the 260-character Run command.
    const int MaxCommand=259;

    static Notice Conflict(){
        return new Notice("Имя J0Vpn в автозапуске уже занято. Если это другая копия, отключите автозапуск в ней. Запись сохранена.",
            "The J0Vpn startup entry is already in use. If it belongs to another copy, turn off startup there. The entry was kept.");
    }
    static Notice AccessError(){
        return new Notice("Не удалось проверить или изменить автозапуск. Проверьте права доступа и расположение J0Vpn.exe.",
            "Unable to check or change startup. Check permissions and the location of J0Vpn.exe.");
    }
    static string CurrentExe(){
        using(var process=Process.GetCurrentProcess())return process.MainModule.FileName;
    }
    static string[] TempRoots(){
        return new[]{
            Path.GetTempPath(),Environment.GetEnvironmentVariable("TEMP"),Environment.GetEnvironmentVariable("TMP"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Temp")
        };
    }
    static bool ValidPath(string path){
        if(String.IsNullOrEmpty(path) || path.Length+1+Suffix.Length>MaxCommand ||
           !Regex.IsMatch(path,@"^[A-Za-z]:\\") || path.Any(char.IsControl) ||
           path.Substring(3).IndexOfAny(new[]{'/','"','<','>',':','|','?','*','%'})>=0)return false;
        string[] parts=path.Substring(3).Split('\\');
        if(!parts.Last().Equals("J0Vpn.exe",StringComparison.OrdinalIgnoreCase))return false;
        foreach(string part in parts){
            if(part.Length==0 || part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal) ||
               Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
        }
        return true;
    }
    static bool Temporary(string path,string[] roots){
        return roots.Any(root=>!String.IsNullOrWhiteSpace(root) &&
            path.StartsWith(root.Replace('/','\\').TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase));
    }
    static string ParseCommand(string command){
        if(String.IsNullOrEmpty(command) || command.Length<=1+Suffix.Length || command.Length>MaxCommand ||
           command[0]!='"' || !command.EndsWith(Suffix,StringComparison.Ordinal))return null;
        string path=command.Substring(1,command.Length-1-Suffix.Length);
        return ValidPath(path)?path:null;
    }
    internal static bool Matches(string command,string path){
        return ValidPath(path) && String.Equals(ParseCommand(command),path,StringComparison.OrdinalIgnoreCase);
    }
    // null means absent. Any unsupported value is occupied, never an empty slot.
    // The delegates isolate all filesystem checks from the command policy.
    internal static string Plan(string before,string path,bool enable,string[] tempRoots,
                                Func<string,bool> localFile,Func<string,bool> missingFile){
        if(!enable){
            if(before!=null && !Matches(before,path))throw Conflict();
            return null;
        }
        if(!ValidPath(path))
            throw new Notice("Переместите J0Vpn.exe в постоянную папку с коротким путём на локальном диске и снова включите автозапуск.",
                "Move J0Vpn.exe to a permanent folder with a short local path, then enable startup again.");
        if(Temporary(path,tempRoots))
            throw new Notice("J0Vpn запущен из временной папки. Переместите приложение, например в «Документы», запустите оттуда и снова включите автозапуск.",
                "J0Vpn is running from a temporary folder. Move it to a permanent folder such as Documents, run it there and enable startup again.");
        if(!localFile(path))
            throw new Notice("Выберите постоянную папку на локальном диске без ссылок и точек подключения.",
                "Use a permanent folder on a local disk without links or mount points.");
        if(before!=null){
            string oldPath=ParseCommand(before);
            if(oldPath==null)throw Conflict();
            if(String.Equals(oldPath,path,StringComparison.OrdinalIgnoreCase))return before;
            // A moved installation may reclaim its exact obsolete entry on explicit enable only.
            if(!missingFile(oldPath))throw Conflict();
        }
        return "\""+path+Suffix;
    }
    static bool CheckFile(string path,bool expectMissing){
        string current=path.Substring(0,3);
        if(new DriveInfo(current).DriveType!=DriveType.Fixed)return false;
        // Walk from the local root first. Do not follow junctions into a different volume or a share.
        string[] parts=path.Substring(3).Split('\\');
        for(int i=0;i<parts.Length;i++){
            current=Path.Combine(current,parts[i]);
            FileAttributes attrs;
            try{attrs=File.GetAttributes(current);}
            catch(FileNotFoundException){return expectMissing;}
            catch(DirectoryNotFoundException){return expectMissing;}
            if((attrs&FileAttributes.ReparsePoint)!=0 ||
               ((attrs&FileAttributes.Directory)!=0)!=(i<parts.Length-1))return false;
        }
        return !expectMissing;
    }

    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int RegQueryValueExW(SafeRegistryHandle key,string name,IntPtr reserved,out uint kind,
                                      [Out]byte[] bytes,ref uint size);

    // Query only our value, with a fixed maximum. Preserve unknown types and malformed REG_SZ data.
    internal static string Decode(int result,uint kind,byte[] bytes,uint size){
        if(result==2)return null; // ERROR_FILE_NOT_FOUND
        if(result==234)return ""; // ERROR_MORE_DATA
        if(result!=0)throw AccessError();
        if(kind!=1 || size<2 || size%2!=0 || size>bytes.Length || size>(MaxCommand+1)*2 ||
           bytes[size-1]!=0 || bytes[size-2]!=0)return "";
        try{return new UnicodeEncoding(false,false,true).GetString(bytes,0,(int)size-2);}
        catch(DecoderFallbackException){return "";}
    }
    static string Read(RegistryKey key){
        if(key==null)return null;
        byte[] bytes=new byte[(MaxCommand+1)*2];
        uint size=(uint)bytes.Length,kind;
        int result=RegQueryValueExW(key.Handle,Entry,IntPtr.Zero,out kind,bytes,ref size);
        return Decode(result,kind,bytes,size);
    }
    public static bool IsEnabled(){
        try{
            string exe=CurrentExe();
            if(!ValidPath(exe))return false;
            using(var key=Registry.CurrentUser.OpenSubKey(KeyName,false))return Matches(Read(key),exe);
        }catch(Notice){throw;}catch(Exception){throw AccessError();}
    }
    public static void SetEnabled(bool value){
        try{
            string before;
            using(var key=Registry.CurrentUser.OpenSubKey(KeyName,false))before=Read(key);
            string after=Plan(before,CurrentExe(),value,value?TempRoots():null,
                path=>CheckFile(path,false),path=>CheckFile(path,true));
            if(String.Equals(before,after,StringComparison.Ordinal))return;
            using(var key=Registry.CurrentUser.OpenSubKey(KeyName,true) ??
                          (before==null && after!=null?Registry.CurrentUser.CreateSubKey(KeyName):null)){
                if(key==null || !String.Equals(Read(key),before,StringComparison.Ordinal))throw Conflict();
                if(after==null)key.DeleteValue(Entry,false);
                else key.SetValue(Entry,after,RegistryValueKind.String);
            }
        }catch(Notice){throw;}catch(Exception){throw AccessError();}
    }
}
}

