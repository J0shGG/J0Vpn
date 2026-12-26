using System;
using System.IO;
using System.IO.Compression;

namespace J0Vpn {
static class EngineBundle {
    // Only the desktop startup path unpacks files. The elevated TUN helper never installs anything.
    public static void Prepare(){
        var target=new DirectoryInfo(Core.Folder);
        foreach(var dir in new[]{target.Parent.Parent,target.Parent,target}){
            dir.Create();
            dir.Refresh();
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected engine folder link.");
        }
        using(var stream=typeof(EngineBundle).Assembly.GetManifestResourceStream("engines.zip"))
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
            foreach(string name in new[]{"xray.exe","sing-box.exe","xray-LICENSE.txt","sing-box-LICENSE.txt","GPL-3.0.txt","THIRD-PARTY.txt"}){
                string path=Path.Combine(Core.Folder,name);
                if(File.Exists(path))continue;
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    using(var input=zip.GetEntry(name).Open())
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        input.CopyTo(output);
                    File.Move(temp,path);
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }
        Core.Verify(Core.Xray);
        Core.Verify(Core.Box);
    }
}
}
