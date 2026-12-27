using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;

namespace J0Vpn {
internal static class UpdateInstall {
    const string Marker="J0VPN_UPDATE_RESTART";
    static readonly Version Current=typeof(UpdateInstall).Assembly.GetName().Version;
    static string restart;
    static string Signal(string id){return @"Local\J0Vpn-update-"+id;}
    static string HelperName(string id){return "J0Vpn-update-"+id+".exe";}
    static bool ValidId(string id){
        Guid g;
        return Guid.TryParseExact(id,"N",out g) && id==g.ToString("N");
    }
    static bool LocalFile(string path){
        if(path.Length<4 || path[1]!=':' || new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)return false;
        using(var user=WindowsIdentity.GetCurrent())
            if(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))return false;
        for(string p=path;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static string Hash(Stream stream){
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(stream));
    }
    static void Remove(string path){
        try{if(File.Exists(path) && LocalFile(path))File.Delete(path);}catch{}
    }
    static void RemoveHelper(string path){
        if(!File.Exists(path))return;
        ThreadPool.QueueUserWorkItem(delegate{
            for(int i=0;i<50 && File.Exists(path);i++){Thread.Sleep(100);Remove(path);}
        });
    }
    static ProcessStartInfo Command(string path,string args){
        return new ProcessStartInfo(path,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
    }

    // Start a copy of the running client, never execute a download as an installer.
    // The caller must exit only after both processes agree on the handoff.
    internal static bool Begin(byte[] verifiedExe,byte[] signedManifest,bool atLogon){
        string helper=null,stage=null;
        bool handedOff=false;
        try{
            using(var self=Process.GetCurrentProcess()){
                string path=self.MainModule.FileName;
                if(!String.Equals(Path.GetFileName(path),"J0Vpn.exe",StringComparison.OrdinalIgnoreCase) ||
                   !LocalFile(path) || !UpdateFeed.Verify(verifiedExe,signedManifest,Current))return false;
                string id=Guid.NewGuid().ToString("N"), copy=Path.Combine(Path.GetDirectoryName(path),HelperName(id));
                using(var output=new FileStream(copy+".new",FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stage=copy+".new";output.Write(verifiedExe,0,verifiedExe.Length);output.Flush(true);
                }
                File.Copy(path,copy,false);
                helper=copy;
                using(var original=File.OpenRead(path))
                using(var clone=File.OpenRead(helper))
                using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id)))
                using(var go=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id)+"-go")){
                    if(!LocalFile(helper)||Hash(original)!=Hash(clone)||File.Exists(helper+".config"))return false;
                    string args="--apply-update "+self.Id+(atLogon?" 1 ":" 0 ")+Convert.ToBase64String(signedManifest);
                    using(var child=Process.Start(Command(helper,args))){
                        for(int i=0;i<50;i++){
                            if(ready.WaitOne(100)){
                                handedOff=!child.HasExited && go.Set();
                                return handedOff;
                            }
                            if(child.HasExited)return false;
                        }
                        return false;
                    }
                }
            }
        }catch{return false;}
        finally{if(!handedOff){Remove(stage);Remove(helper);RemoveHelper(helper);}}
    }

    internal static int Helper(string[] args){
        try{
            int pid;
            if(args.Length!=4||args[0]!="--apply-update"||!int.TryParse(args[1],out pid)||
               (args[2]!="0"&&args[2]!="1")||args[3].Length>5500)return 2;
            using(var self=Process.GetCurrentProcess())
            using(var parent=Process.GetProcessById(pid)){
                string copy=self.MainModule.FileName,name=Path.GetFileName(copy);
                if(name.Length!=HelperName(new string('0',32)).Length)return 2;
                string id=name.Substring("J0Vpn-update-".Length,32);
                if(!ValidId(id)||name!=HelperName(id)||!LocalFile(copy))return 2;
                string path=Path.Combine(Path.GetDirectoryName(copy),"J0Vpn.exe");
                if(!String.Equals(parent.MainModule.FileName,path,StringComparison.OrdinalIgnoreCase)||!LocalFile(path))return 2;
                string oldHash,newHash,stage=copy+".new";
                using(var clone=File.OpenRead(copy))oldHash=Hash(clone);
                using(var original=File.OpenRead(path))if(Hash(original)!=oldHash)return 2;
                using(var ready=EventWaitHandle.OpenExisting(Signal(id)))
                using(var go=EventWaitHandle.OpenExisting(Signal(id)+"-go")){
                    if(!LocalFile(stage)||new FileInfo(stage).Length>100*1024*1024)return 2;
                    var file=File.ReadAllBytes(stage);
                    var package=UpdateFeed.VerifyPackage(file,Convert.FromBase64String(args[3]),Current);
                    if(package==null)return 2;
                    using(var bytes=new MemoryStream(file))newHash=Hash(bytes);
                    var app=AssemblyName.GetAssemblyName(stage);
                    if(app.Name!="J0Vpn"||app.Version!=package.Version)return 2;
                    ready.Set();
                    if(!go.WaitOne(5000)||!parent.WaitForExit(30000))return 1;
                }
                return Replace(path,stage,id,oldHash,newHash,args[2]=="1"?"--startup":"");
            }
        }catch{return 1;}
    }

    static bool Matches(string path,string expected){
        if(!LocalFile(path))return false;
        using(var file=File.OpenRead(path))return Hash(file)==expected;
    }
    static int Replace(string path,string stage,string id,string oldHash,string newHash,string args){
        string backup=stage+".bak";
        using(var started=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id)+"-started"))
        try{
            if(!Matches(path,oldHash))return 2;
            try{
                if(!Matches(stage,newHash)||File.Exists(backup))throw new IOException();
                File.Replace(stage,path,backup);
                if(!Matches(backup,oldHash))return 2;
                using(var child=Launch(path,args,id,newHash)){
                    for(int i=0;i<200;i++){
                        if(started.WaitOne(100)){Remove(backup);return 0;}
                        if(child.HasExited)break;
                    }
                    // Keep the backup if a slow or stalled process still owns the file.
                    if(!child.HasExited)return 1;
                }
            }catch{}
            if(!File.Exists(path) && Matches(backup,oldHash))File.Move(backup,path);
            if(!Matches(path,oldHash)){
                if(!Matches(path,newHash)||!Matches(backup,oldHash))return 2;
                File.Replace(backup,path,null);
            }
            using(Launch(path,args,id,oldHash))started.WaitOne(5000);
            return 1;
        }finally{Remove(stage);}
    }
    static Process Launch(string path,string args,string id,string expected){
        var cmd=Command(path,args);
        cmd.EnvironmentVariables[Marker]=id;
        using(var file=File.OpenRead(path)){
            if(!LocalFile(path)||Hash(file)!=expected)throw new IOException();
            return Process.Start(cmd);
        }
    }

    internal static bool AfterRestart(){
        restart=Environment.GetEnvironmentVariable(Marker);
        Environment.SetEnvironmentVariable(Marker,null);
        return ValidId(restart);
    }
    internal static void Ready(){
        if(!ValidId(restart))return;
        try{
            using(var started=EventWaitHandle.OpenExisting(Signal(restart)+"-started"))started.Set();
        }catch(WaitHandleCannotBeOpenedException){return;}
        RemoveHelper(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,HelperName(restart)));
    }
}
}
