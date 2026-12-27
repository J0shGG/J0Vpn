using System;
using System.IO;
using System.Reflection;
using System.Threading;

#if NEW
[assembly: AssemblyVersion("1.2.4.0")]
#else
[assembly: AssemblyVersion("1.2.3.0")]
#endif

namespace J0Vpn {
// A synthetic client. This program never loads a profile, touches startup or opens a network connection.
class UpdateInstallTests {
    static int Main(string[] args){
        if(args.Length>0 && args[0]=="--apply-update")return UpdateInstall.Helper(args);
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        if(UpdateInstall.AfterRestart()){
            var version=typeof(UpdateInstallTests).Assembly.GetName().Version;
            if(File.Exists(Path.Combine(folder,"fail-new")) && version.Build==4)return 10;
            UpdateInstall.Ready();
            Thread.Sleep(650);
            File.WriteAllText(Path.Combine(folder,"result"),version+" "+String.Join(",",args));
            return 0;
        }
        var binary=File.ReadAllBytes(Path.Combine(folder,"next.bin"));
        var manifest=File.ReadAllBytes(Path.Combine(folder,"update.txt"));
        if(args.Length!=1)return 3;
        string mode=args[0];
        if(mode=="signature")manifest[0]^=1;
        if(mode=="damaged")binary[7]^=1;
        bool expected=mode=="success"||mode=="startup"||mode=="rollback"||mode=="tamper";
        bool result=System.Threading.Tasks.Task.Run(()=>UpdateInstall.Begin(binary,manifest,mode=="startup")).Result;
        if(result!=expected)return 4;
        if(mode=="tamper"){
            var staged=Directory.GetFiles(folder,"J0Vpn-update-*.exe.new");
            if(staged.Length!=1)return 5;
            File.WriteAllBytes(staged[0],new byte[]{1,2,3});
        }
        return 0;
    }
}
}
