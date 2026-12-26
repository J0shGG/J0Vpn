using System;
using System.Text;
using J0Vpn;

// Standalone tests. Only call the pure command planner and value decoder.
// No queries to the registry, filesystem, environment or running processes.
public static class StartupTests {
    const string Exe=@"D:\Мои приложения\VPN & Tools\J0Vpn.exe";
    const string Old=@"C:\Apps\VPN\J0Vpn.exe";
    const string Temp=@"C:\Profiles\Sample\Local\Temp";
    static readonly string[] Roots={Temp+@"\",@"D:\Рабочие файлы\Временные",null,""};
    static int checks;
    static void Check(bool success,string detail){
        if(!success)throw new Exception(detail);
        checks++;
    }
    static string Command(string exe){return "\""+exe+"\" --startup";}
    static void Reject(Action operation){
        try{operation();}
        catch(Notice ex){
            Check(!String.IsNullOrWhiteSpace(ex.Message) && !String.IsNullOrWhiteSpace(ex.English),"Missing translation");
            return;
        }
        throw new Exception("Unsafe startup change was accepted.");
    }
    static bool Never(string path){throw new Exception("Unexpected simulated file query.");}
    static string Plan(string current,string exe,bool enable){
        return Startup.Plan(current,exe,enable,Roots,p=>p==exe,Never);
    }
    public static int Main(){
        string expected=Command(Exe),before=Command(Old);
        Check(Plan(null,Exe,true)==expected,"Quoted command with Unicode and spaces");
        Check(Startup.Matches(expected,Exe),"Current command");
        Check(Startup.Matches(expected,Exe.ToLowerInvariant()),"Windows case-insensitive path");
        Check(!Startup.Matches(before,Exe),"Moved command should not report enabled");
        Check(Plan(expected,Exe,true)==expected,"Idempotent enable");
        Check(Plan(expected,Exe,false)==null && Plan(null,Exe,false)==null,"Idempotent disable");
        Check(Startup.Plan(before,Exe,true,Roots,path=>path==Exe,path=>path==Old)==expected,"Explicit relocation");
        Reject(()=>Startup.Plan(before,Exe,true,Roots,path=>true,path=>false));
        Reject(()=>Plan(before,Exe,false));
        Reject(()=>Startup.Plan(null,Exe,true,Roots,path=>false,Never));
        foreach(string value in new[]{"",Exe+" --startup",Command(@"D:\Tools\Other.exe"),expected+" --tun",
            expected+" ",expected.Replace("--startup","--STARTUP"),expected+"\0",Command(@"\\host\share\J0Vpn.exe"),
            Command(@"C:\Bad\..\J0Vpn.exe"),"\""+Exe+"\"","cmd /c "+expected}){
            Check(!Startup.Matches(value,Exe),"Foreign command falsely recognized");
            Reject(()=>Plan(value,Exe,true));
            Reject(()=>Plan(value,Exe,false));
        }
        foreach(string path in new[]{null,"","J0Vpn.exe",@"C:J0Vpn.exe",@"\Apps\J0Vpn.exe",@"C:/Apps/J0Vpn.exe",
            @"\\host\share\J0Vpn.exe",@"\\?\C:\Apps\J0Vpn.exe",@"C:\Apps\Other.exe",@"D:\Apps\..\J0Vpn.exe",
            @"D:\Apps\.\J0Vpn.exe",@"D:\Apps\\J0Vpn.exe",@"D:\Folder.\J0Vpn.exe",@"D:\Folder \J0Vpn.exe",
            @"D:\CON\J0Vpn.exe",@"D:\path:stream\J0Vpn.exe",@"D:\%TEMP%\J0Vpn.exe",@"D:\bad""name\J0Vpn.exe",
            "C:\\line\nbreak\\J0Vpn.exe",Temp+@"\J0Vpn.exe",Temp.ToUpperInvariant()+@"\app\J0Vpn.exe",
            @"D:\Рабочие файлы\Временные\J0Vpn.exe", "C:\\"+new string('a',240)+"\\J0Vpn.exe"}){
            Reject(()=>Startup.Plan(null,path,true,Roots,Never,Never));
        }
        string sibling=Temp+@"-backup\J0Vpn.exe";
        Check(Plan(null,sibling,true)==Command(sibling),"TEMP boundary");
        string limit=@"C:\"+new string('a',259-Command(@"C:\x\J0Vpn.exe").Length+1)+@"\J0Vpn.exe";
        Check(Plan(null,limit,true).Length==259,"Last safe command length");
        Reject(()=>Plan(null,limit.Insert(3,"a"),true));
        byte[] text=Encoding.Unicode.GetBytes(expected+"\0");
        uint length=(uint)text.Length;
        Check(Startup.Decode(0,1,text,length)==expected,"REG_SZ");
        Check(Startup.Decode(2,0,text,0)==null,"Absent value");
        Check(Startup.Decode(234,1,text,2048)=="","Oversized value");
        foreach(uint kind in new uint[]{0,2,3,4,7,11})Check(Startup.Decode(0,kind,text,length)=="","Unexpected value kind");
        foreach(uint count in new uint[]{0,1,length-1,length-2,length+2})Check(Startup.Decode(0,1,text,count)=="","Malformed value length");
        Check(Startup.Decode(0,1,new byte[]{0,216,0,0},4)=="","Invalid UTF-16");
        Reject(()=>Startup.Decode(5,1,text,length));
        Console.WriteLine("PASS  "+checks+" pure startup checks");
        return 0;
    }
}

