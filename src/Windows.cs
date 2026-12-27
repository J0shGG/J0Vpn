using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace J0Vpn {
static class Store {
    public static string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"J0Vpn");
    public static string FileOf(string key){return Path.Combine(Folder,key+".dat");}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool MoveFileEx(string from,string to,int flags);
    public static void Save(string key,object obj){
        Directory.CreateDirectory(Folder);
        byte[] raw=Encoding.UTF8.GetBytes(Codec.Write(obj));
        byte[] bytes;
        try{bytes=ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser);}
        finally{Array.Clear(raw,0,raw.Length);}
        string dest=FileOf(key),tmp=dest+"."+Guid.NewGuid().ToString("N");
        try{
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(bytes,0,bytes.Length);f.Flush(true);
            }
            if(!MoveFileEx(tmp,dest,9))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        } finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    // A hard termination between writing a DPAPI blob and the rename can leave
    // an encrypted staging file. Only touch our exact, top-level staging names.
    static void ClearStaging(){
        try{
            if(!Directory.Exists(Folder) || (File.GetAttributes(Folder)&FileAttributes.ReparsePoint)!=0)return;
            foreach(string prefix in new[]{"settings.dat.","proxy.dat."}){
                foreach(string file in Directory.EnumerateFiles(Folder,prefix+"*",SearchOption.TopDirectoryOnly)){
                    string name=Path.GetFileName(file);
                    Guid id;
                    if(name.Length!=prefix.Length+32 || !name.StartsWith(prefix,StringComparison.Ordinal) ||
                       !Guid.TryParseExact(name.Substring(prefix.Length),"N",out id))continue;
                    try{
                        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0 &&
                           File.GetLastWriteTimeUtc(file)<DateTime.UtcNow.AddMinutes(-1))File.Delete(file);
                    }catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public static T Load<T>(string key) where T:new(){
        if(key=="settings")ClearStaging();
        if(!File.Exists(FileOf(key)))return new T();
        string file=FileOf(key);
        if(new FileInfo(file).Length>32000000)throw new InvalidDataException();
        var raw=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
        try{return Codec.Read<T>(Encoding.UTF8.GetString(raw));}
        finally{Array.Clear(raw,0,raw.Length);}
    }
}
static class NetworkTarget {
    public static bool IsPublic(IPAddress ip){
        if(ip==null || IPAddress.IsLoopback(ip))return false;
        byte[] b=ip.GetAddressBytes();
        if(ip.AddressFamily==AddressFamily.InterNetworkV6){
            // Global unicast only. Exclude transition, special-purpose and documentation prefixes.
            return ip.ScopeId==0 && (b[0]&224)==32 &&
                !(b[0]==32 && (b[1]==2 || (b[1]==1 && (b[2]<2 || (b[2]==13 && b[3]==184))))) &&
                !(b[0]==63 && b[1]==255 && b[2]<16);
        }
        if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
        int a=b[0],c=b[1],d=b[2];
        return !(a==0 || a==10 || a==127 || a>=224 || (a==100 && c>=64 && c<=127) ||
                 (a==169 && c==254) || (a==172 && c>=16 && c<=31) ||
                 (a==192 && (c==168 || (c==0 && (d==0 || d==2)) || (c==88 && d==99))) ||
                 (a==198 && (c==18 || c==19 || (c==51 && d==100))) || (a==203 && c==0 && d==113));
    }
    public static IPAddress Resolve(string host,int family=0,int lookup=0){
        if(family<0 || family>3)throw new Notice("Выберите версию IP.","Select an IP version.");
        IPAddress literal;
        IPAddress[] candidates;
        if(IPAddress.TryParse(host,out literal))candidates=new[]{literal};
        else if(lookup!=0)candidates=EncryptedLookup.Resolve(host,family,lookup);
        else {
            if(!EncryptedLookup.IsDomain(host))
                throw new Notice("Нужен публичный адрес сервера.","A public server address is required.");
            var result=Dns.GetHostAddressesAsync(host);
            try{
                if(!result.Wait(8000))throw new Notice("Истекло время ожидания DNS.","DNS lookup timed out.");
                candidates=result.Result;
            }catch(AggregateException){throw new Notice("Системный DNS не нашёл адрес. Проверьте сеть или выберите DNS через HTTPS.","System DNS could not resolve the host. Check the network or select DNS over HTTPS.");}
        }
        // Keep DNS order within the selected family. A strict choice must never fall back.
        AddressFamily preferred=(family==1 || family==3)?AddressFamily.InterNetworkV6:AddressFamily.InterNetwork;
        var allowed=candidates.Where(IsPublic)
            .Where(a=>family<2 || a.AddressFamily==preferred)
            .OrderBy(a=>a.AddressFamily==preferred?0:1).FirstOrDefault();
        if(allowed==null){
            if(family==2)throw new Notice("Нет публичного IPv4-адреса. Проверьте выбор версии IP.","No public IPv4 address. Check the IP version.");
            if(family==3)throw new Notice("Нет публичного IPv6-адреса. Проверьте выбор версии IP.","No public IPv6 address. Check the IP version.");
            throw new Notice("Нужен публичный адрес сервера.","A public server address is required.");
        }
        return allowed;
    }
}
static class Subscription {
    public static string Get(string url,int lookup=0){
        Uri u;
        if(!Uri.TryCreate(url,UriKind.Absolute,out u)||u.Scheme!="https"||u.UserInfo!="")throw new Notice("Введите HTTPS-ссылку на подписку.");
        if(u.IsLoopback || u.Port<1 || u.HostNameType==UriHostNameType.Basic || url.Length>16384 || u.Fragment!="" || url.Any(char.IsControl))
            throw new Notice("Введите HTTPS-ссылку на подписку.");
        IPAddress address=NetworkTarget.Resolve(u.IdnHost.Trim('[',']'),0,lookup);
        // Connect to the vetted IP directly. Keep the original authority for TLS SNI and certificate validation.
        var req=(HttpWebRequest)WebRequest.Create(new UriBuilder(u){Host=address.ToString()}.Uri);
        req.Proxy=null;
        req.Host=u.HostNameType==UriHostNameType.Dns?
            u.IdnHost+(u.IsDefaultPort?"":":"+u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)):u.Authority;
        // Do not share a pooled TLS connection between different subscriptions at the same IP.
        req.ConnectionGroupName=Guid.NewGuid().ToString("N");
        req.ServerCertificateValidationCallback=(sender,cert,chain,errors)=>errors==System.Net.Security.SslPolicyErrors.None;
        req.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        req.Timeout=12000;req.ReadWriteTimeout=12000;req.AllowAutoRedirect=false;
        req.MaximumResponseHeadersLength=32;req.KeepAlive=false;
        req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        req.UserAgent="J0Vpn/0.3.7 (Windows x64)";
        try{
            using(var timeout=new Timer(_=>req.Abort(),null,18000,Timeout.Infinite))
            using(var res=(HttpWebResponse)req.GetResponse()){
                if(res.StatusCode!=HttpStatusCode.OK)
                    throw new Notice("Нужна прямая HTTPS-ссылка без перенаправлений.","A direct HTTPS link without redirects is required.");
                using(var input=res.GetResponseStream())return ReadText(input);
            }
        }catch(WebException e){
            if(e.Response!=null)e.Response.Close();
            throw;
        }
    }
    internal static string ReadText(Stream input){
        using(var bytes=new MemoryStream()){
            byte[] buf=new byte[16384];int n;
            try{
                while((n=input.Read(buf,0,buf.Length))>0){
                    if(bytes.Length+n>2000000)throw new Notice("Подписка превышает 2 МБ.");
                    bytes.Write(buf,0,n);
                }
                return new UTF8Encoding(false,true).GetString(bytes.GetBuffer(),0,(int)bytes.Length);
            }catch(DecoderFallbackException){
                throw new Notice("Подписка содержит некорректный текст UTF-8. Проверьте ссылку и формат подписки.",
                    "The subscription contains invalid UTF-8. Check the URL and subscription format.");
            }finally{
                Array.Clear(buf,0,buf.Length);
                Array.Clear(bytes.GetBuffer(),0,(int)bytes.Length);
            }
        }
    }
}
public class ProxyState {
    public string Before,Endpoint;
    public int Enabled;
    public bool Expanded;
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    [DllImport("wininet.dll")]static extern bool InternetSetOption(IntPtr h,int option,IntPtr buf,int size);
    static void Refresh(){InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0);InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0);}
    static void Check(RegistryKey k){
        if(k==null || !Object.Equals(k.GetValue("ProxyEnable",0),0) || !String.IsNullOrEmpty(k.GetValue("AutoConfigURL") as string))
            throw new Notice("Уже включён прокси Windows. Отключите его в параметрах Windows перед подключением.");
    }
    public static void Check(){
        using(var k=Registry.CurrentUser.OpenSubKey(Key))Check(k);
    }
    static bool IsEndpoint(string endpoint){
        const string prefix="127.0.0.1:";
        int port;
        return endpoint!=null && endpoint.StartsWith(prefix,StringComparison.Ordinal) &&
            int.TryParse(endpoint.Substring(prefix.Length),out port) && port>=1024 && port<=65535 &&
            endpoint==prefix+port;
    }
    internal bool CanRestore(string current){
        // A recovery record can only revert a disabled proxy which we replaced ourselves.
        return (Enabled==0 || Enabled==-1) && IsEndpoint(Endpoint) && current==Endpoint;
    }
    public static bool Owns(string endpoint){
        using(var k=Registry.CurrentUser.OpenSubKey(Key))
            return k!=null && Object.Equals(k.GetValue("ProxyEnable",0),1) &&
                String.IsNullOrEmpty(k.GetValue("AutoConfigURL") as string) &&
                (k.GetValue("ProxyServer",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string)==endpoint;
    }
    public static void Enable(string endpoint){
        if(!IsEndpoint(endpoint))throw new ArgumentException("endpoint");
        using(var k=Registry.CurrentUser.OpenSubKey(Key,true)){
            Check(k);
            var previous=k.GetValue("ProxyServer",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(previous!=null && !(previous is string))
                throw new Notice("Неподдерживаемый тип настройки прокси Windows.","Unsupported Windows proxy setting.");
            Store.Save("proxy",new ProxyState{Before=previous as string,Endpoint=endpoint,
                Expanded=previous!=null && k.GetValueKind("ProxyServer")==RegistryValueKind.ExpandString,
                Enabled=k.GetValue("ProxyEnable")==null?-1:0});
            // Another client can take over while the recovery record is being persisted.
            try{
                Check(k);
                if(!Object.Equals(previous,k.GetValue("ProxyServer",null,RegistryValueOptions.DoNotExpandEnvironmentNames)))
                    throw new Notice("Параметры прокси Windows изменились. Повторите подключение.","Windows proxy settings changed. Reconnect to continue.");
            }catch{File.Delete(Store.FileOf("proxy"));throw;}
            try{
                k.SetValue("ProxyServer",endpoint,RegistryValueKind.String);
                k.SetValue("ProxyEnable",1);
            }catch{Restore();throw;}
        }
        Refresh();
    }
    public static void Restore(){
        if(!File.Exists(Store.FileOf("proxy")))return;
        var old=Store.Load<ProxyState>("proxy");
        using(var k=Registry.CurrentUser.OpenSubKey(Key,true)){
            if(old.CanRestore(k.GetValue("ProxyServer",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string)){
                if(old.Enabled<0)k.DeleteValue("ProxyEnable",false);else k.SetValue("ProxyEnable",old.Enabled);
                if(old.Before==null)k.DeleteValue("ProxyServer",false);else k.SetValue("ProxyServer",old.Before,old.Expanded?RegistryValueKind.ExpandString:RegistryValueKind.String);
                Refresh();
            }
        }
        File.Delete(Store.FileOf("proxy"));
    }
}
sealed class Core : IDisposable {
    public static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"J0Vpn","engines","0.3.1");
    public static readonly string Xray=Path.Combine(Folder,"xray.exe");
    public static readonly string Box=Path.Combine(Folder,"sing-box.exe");
    [DllImport("kernel32.dll")]static extern IntPtr CreateJobObject(IntPtr a,string n);
    [DllImport("kernel32.dll")]static extern bool SetInformationJobObject(IntPtr h,int info,IntPtr data,int n);
    [DllImport("kernel32.dll")]static extern bool AssignProcessToJobObject(IntPtr h,IntPtr proc);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    IntPtr job;
    Process proc;
    public bool Alive {get{return proc!=null&&!proc.HasExited;}}
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr rows,ref int length,bool sort,int family,int type,uint reserved);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint sharing,IntPtr security,uint disposition,uint flags,IntPtr template);
    // MIB_TCPTABLE_OWNER_PID with AF_INET and TCP_TABLE_OWNER_PID_LISTENER.
    public static bool OwnsPort(int port,int pid){
        int n=0;
        GetExtendedTcpTable(IntPtr.Zero,ref n,false,2,3,0);
        // Listening sockets can change between the sizing and data calls.
        if(n<4 || n>16000000)return false;
        n+=4096;
        IntPtr rows=Marshal.AllocHGlobal(n);
        try{
            if(GetExtendedTcpTable(rows,ref n,false,2,3,0)!=0)return false;
            int count=Marshal.ReadInt32(rows);
            for(int i=0;i<count && i<(n-4)/24;i++){
                int offset=4+i*24;
                if(Marshal.ReadInt32(rows,offset+4)==0x0100007f &&
                   Marshal.ReadByte(rows,offset+8)==port/256 && Marshal.ReadByte(rows,offset+9)==port%256 &&
                   Marshal.ReadInt32(rows,offset+20)==pid)return true;
            }
            return false;
        }finally{Marshal.FreeHGlobal(rows);}
    }
    public static void Verify(string path){
        if(path!=Box && path!=Xray)throw new InvalidOperationException();
        if(!File.Exists(path))throw new Notice("Не найден "+Path.GetFileName(path)+". Перезапустите J0Vpn.","Missing "+Path.GetFileName(path)+". Restart J0Vpn.");
        using(var sha=SHA256.Create())using(var stream=File.OpenRead(path)){
            var digest=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
            if(digest!=(path==Box?"221A7ECB4E3CAA723F77976ED4E085D625F54D776D1425492AEEF4A90CB814D6":"AE822A90C80378365C4656B6606B3F226D36AA7CD4C1255C37FB8F031FCAB3EB"))
                throw new Notice("Контрольная сумма "+Path.GetFileName(path)+" не совпала. Запуск заблокирован.","Checksum mismatch for "+Path.GetFileName(path)+". Startup blocked.");
        }
    }
    public static void Check(string path,string json){
        using(var core=new Core()){
            core.Launch(path,json,true);
            if(!core.proc.WaitForExit(8000))
                throw new Notice("Время проверки конфигурации истекло.","Configuration check timed out.");
            if(core.proc.ExitCode!=0)
                throw new Notice("Ядро отклонило конфигурацию. Проверьте ссылку и настройки.","The engine rejected the configuration. Check your link and settings.");
        }
    }
    public void Start(string path,string json){Launch(path,json,false);}
    void Launch(string path,string json,bool check){
        if(path!=Box && path!=Xray)throw new InvalidOperationException();
        if(job!=IntPtr.Zero || proc!=null)throw new InvalidOperationException();
        if(!File.Exists(path))throw new Notice("Не найден "+Path.GetFileName(path)+". Перезапустите J0Vpn.","Missing "+Path.GetFileName(path)+". Restart J0Vpn.");
        var dirs=new Stack<SafeFileHandle>();
        try{
            var parts=new Stack<DirectoryInfo>();
            for(var d=new FileInfo(path).Directory;d!=null && d.Parent!=null;d=d.Parent)parts.Push(d);
            // Lock each parent against renaming. Never follow a user-supplied reparse point.
            foreach(var dir in parts){
                var h=CreateFile(dir.FullName,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                dirs.Push(h);
                if(h.IsInvalid || (File.GetAttributes(dir.FullName)&FileAttributes.ReparsePoint)!=0)
                    throw new Notice("Не удалось проверить папку ядра.","Unable to verify the engine directory.");
            }
            using(var guard=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException();
                Verify(path);
                StartVerified(path,json,check);
            }
        }catch{
            Dispose();throw;
        }finally{foreach(var h in dirs)h.Dispose();}
    }
    void StartVerified(string path,string json,bool check){
        job=CreateJobObject(IntPtr.Zero,null);
        var data=Marshal.AllocHGlobal(144);
        try{
            Marshal.Copy(new byte[144],0,data,144);Marshal.WriteInt32(data,16,0x2000);
            if(!SetInformationJobObject(job,9,data,144))throw new Notice("Не удалось создать группу процессов.");
        }finally{Marshal.FreeHGlobal(data);}
        string args=path==Box?(check?"check -c stdin":"run -c stdin"):
            (check?"run -test -format json -c stdin:":"run -format json -c stdin:");
        var info=new ProcessStartInfo(path,args){
            CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory,
            RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true};
        // Do not hand arbitrary user tokens, proxy variables or options to a networking child.
        info.EnvironmentVariables.Clear();
        foreach(string name in new[]{"SystemRoot","WINDIR","SystemDrive","TEMP","TMP","USERPROFILE","LOCALAPPDATA","APPDATA","ProgramData"}){
            string value=Environment.GetEnvironmentVariable(name);
            if(!String.IsNullOrEmpty(value))info.EnvironmentVariables[name]=value;
        }
        info.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
        proc=Process.Start(info);
        if(!AssignProcessToJobObject(job,proc.Handle))throw new Notice("Не удалось включить автоматическую остановку ядра.");
        proc.BeginErrorReadLine();proc.BeginOutputReadLine();
        var bytes=Encoding.UTF8.GetBytes(json);
        try{
            proc.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
            proc.StandardInput.Close();
        }finally{Array.Clear(bytes,0,bytes.Length);}
    }
    public bool OwnsListener(int port){return Alive && OwnsPort(port,proc.Id);}
    public void WaitPort(int port){
        for(int i=0;i<65 && Alive;i++){
            if(OwnsPort(port,proc.Id) && !proc.WaitForExit(120))return;
            Thread.Sleep(80);
        }
        throw new Notice("Ядро не запустилось. Проверьте профиль сервера и локальный порт.",
            "The engine did not start. Check the server profile and local port.");
    }
    // One short-lived, unprivileged CLI query. No profile, credentials or keys are
    // put on its command line. The job object also reaps it if J0Vpn terminates.
    internal static string QueryStats(string executable,int port,CancellationToken cancel=default(CancellationToken)){
        if(port<1024 || port>65535)throw new ArgumentOutOfRangeException("port");
        IntPtr queryJob=CreateJobObject(IntPtr.Zero,null);
        if(queryJob==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
        Process query=null;
        var data=Marshal.AllocHGlobal(144);
        try{
            Marshal.Copy(new byte[144],0,data,144);Marshal.WriteInt32(data,16,0x2000);
            if(!SetInformationJobObject(queryJob,9,data,144))throw new System.ComponentModel.Win32Exception();
            string args="api statsquery --server=127.0.0.1:"+port.ToString(System.Globalization.CultureInfo.InvariantCulture)+
                " -timeout 1 -pattern inbound>>>j0vp-session>>>traffic>>>";
            var info=new ProcessStartInfo(executable,args){
                CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory,
                RedirectStandardError=true,RedirectStandardOutput=true};
            info.EnvironmentVariables.Clear();
            foreach(string name in new[]{"SystemRoot","WINDIR","SystemDrive","TEMP","TMP","USERPROFILE","LOCALAPPDATA","APPDATA","ProgramData"}){
                string value=Environment.GetEnvironmentVariable(name);
                if(!String.IsNullOrEmpty(value))info.EnvironmentVariables[name]=value;
            }
            info.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
            query=Process.Start(info);
            if(!AssignProcessToJobObject(queryJob,query.Handle))throw new System.ComponentModel.Win32Exception();
            var output=new StringBuilder();var error=new StringBuilder();bool overflow=false;
            query.OutputDataReceived+=(s,e)=>{if(e.Data==null)return;lock(output){if(output.Length<65536)output.AppendLine(e.Data);else overflow=true;}};
            query.ErrorDataReceived+=(s,e)=>{if(e.Data==null)return;lock(error){if(error.Length<8192)error.AppendLine(e.Data);}};
            query.BeginOutputReadLine();query.BeginErrorReadLine();
            using(cancel.Register(()=>{try{if(!query.HasExited)query.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}})){
                if(!query.WaitForExit(2500)){
                    try{query.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                    query.WaitForExit(1000);
                    throw new IOException("Xray stats query timed out.");
                }
            }
            query.WaitForExit();
            cancel.ThrowIfCancellationRequested();
            if(query.ExitCode!=0 || overflow)throw new IOException("Xray stats query failed.");
            return output.ToString();
        }finally{
            Marshal.FreeHGlobal(data);
            if(query!=null){
                try{if(!query.HasExited){query.Kill();query.WaitForExit(1000);}}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                query.Dispose();
            }
            CloseHandle(queryJob);
        }
    }
    public void Dispose(){
        if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}
        if(proc!=null){
            try{
                if(!proc.WaitForExit(1000)){proc.Kill();proc.WaitForExit(1000);}
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            proc.Dispose();proc=null;
        }
    }
}
sealed class Tunnel : IDisposable {
    const int Capacity=1024*1024;
    readonly string key="Local\\J0Vpn"+Guid.NewGuid().ToString("N");
    EventWaitHandle stop,ready,done;
    Process child;
    public bool Alive {get{return child!=null && !child.HasExited && done!=null && !done.WaitOne(0);}}

    // A snapshot of this session. The elevated helper never reads or writes the profile store.
    sealed class Request {
        public int ParentId,Port,Stack,Policy,Dns,Mtu;
        public string Address,Password;
        public string[] Apps;
        public Request(){}
        public bool Valid(){
            return ParentId>0 && Port>=1024 && Port<=65535 && Stack>=0 && Stack<=2 && Policy>=0 && Policy<=3 &&
                Dns>=0 && Dns<=2 && (Mtu==1280 || Mtu==1400 || Mtu==1500) && Apps!=null && Apps.Length<=100 &&
                !String.IsNullOrEmpty(Password) && Password.Length<=255 && !Password.Any(char.IsControl);
        }
    }
    static byte[] Seal(Request p,string key){
        var bytes=Encoding.UTF8.GetBytes(Codec.Write(p));
        try{return ProtectedData.Protect(bytes,Encoding.UTF8.GetBytes(key),DataProtectionScope.CurrentUser);}
        finally{Array.Clear(bytes,0,bytes.Length);}
    }
    static Request Read(string key){
        using(var shared=MemoryMappedFile.OpenExisting(key+"Auth",MemoryMappedFileRights.Read))
        using(var view=shared.CreateViewAccessor(0,Capacity,MemoryMappedFileAccess.Read)){
            int length=view.ReadInt32(0);if(length<1 || length>Capacity-4)return null;
            var raw=new byte[length];view.ReadArray(4,raw,0,length);
            var bytes=ProtectedData.Unprotect(raw,Encoding.UTF8.GetBytes(key),DataProtectionScope.CurrentUser);
            try{return Codec.Read<Request>(Encoding.UTF8.GetString(bytes));}
            finally{Array.Clear(bytes,0,bytes.Length);}
        }
    }
    public void Start(int port,IPAddress ip,string password){
        var p=Store.Load<Preferences>("settings");
        if(port!=p.Port)throw new InvalidOperationException();
        Start(p,ip,password);
    }
    public void Start(Preferences p,IPAddress ip,string password){
        if(p.Mode!=0 || stop!=null || !NetworkTarget.IsPublic(ip))throw new InvalidOperationException();
        Core.Verify(Core.Box);
        Request snapshot;string exe;
        using(var self=Process.GetCurrentProcess()){
            exe=self.MainModule.FileName;
            snapshot=new Request{ParentId=self.Id,Port=p.Port,Stack=p.Stack,Policy=p.Policy,Dns=p.Dns,Mtu=p.Mtu,
                Address=ip.ToString(),Password=password,Apps=p.Policy==0?new string[0]:p.Apps.ToArray()};
        }
        if(!snapshot.Valid())throw new Notice("Проверьте параметры TUN.","Check your TUN settings.");
        var secret=Seal(snapshot,key);
        if(secret.Length>Capacity-4)throw new Notice("Слишком большой список приложений.","The application list is too large.");
        stop=new EventWaitHandle(false,EventResetMode.ManualReset,key+"Stop");
        ready=new EventWaitHandle(false,EventResetMode.ManualReset,key+"Ready");
        done=new EventWaitHandle(false,EventResetMode.ManualReset,key+"Done");
        // No endpoint or credentials in command-line arguments, logs or temporary files.
        var info=new ProcessStartInfo(exe,"--tun "+key){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory};
        try{
            using(var shared=MemoryMappedFile.CreateNew(key+"Auth",Capacity))
            using(var view=shared.CreateViewAccessor()){
                view.Write(0,secret.Length);
                view.WriteArray(4,secret,0,secret.Length);
                child=Process.Start(info);
                for(int i=0;i<150 && Alive;i++){
                    if(ready.WaitOne(100) && Alive)return;
                }
            }
        }catch(System.ComponentModel.Win32Exception){throw new Notice("Запуск TUN отменён или заблокирован Windows.");}
        finally{Array.Clear(secret,0,secret.Length);}
        throw new Notice("Не удалось запустить TUN. Отключите другие VPN и проверьте права администратора.");
    }
    static bool AdapterUp(){
        return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n=>
            n.Name=="J0Vpn" && n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up);
    }
    public static int Helper(string[] a){
        if(a==null || a.Length!=2 || a[0]!="--tun" || a[1]==null ||
           !System.Text.RegularExpressions.Regex.IsMatch(a[1],@"\ALocal\\J0Vpn[a-f0-9]{32}\z"))return 2;
        string key=a[1];
        using(var done=EventWaitHandle.OpenExisting(key+"Done")){
            try{
                using(var stop=EventWaitHandle.OpenExisting(key+"Stop"))
                using(var ready=EventWaitHandle.OpenExisting(key+"Ready"))
                using(var self=Process.GetCurrentProcess())
                using(var core=new Core()){
                    var p=Read(key);
                    IPAddress ip;
                    if(p==null || !p.Valid() || !IPAddress.TryParse(p.Address,out ip) ||
                        !NetworkTarget.IsPublic(ip) || stop.WaitOne(0))return 3;
                    using(var parent=Process.GetProcessById(p.ParentId)){
                        if(parent.Id==self.Id || parent.HasExited || parent.SessionId!=self.SessionId ||
                           parent.StartTime.ToUniversalTime()>self.StartTime.ToUniversalTime() ||
                           !String.Equals(parent.MainModule.FileName,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase))return 3;
                        if(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name=="J0Vpn"))return 3;
                        string password=p.Password;
                        string config=Plans.Tunnel(p.Port,ip.ToString(),p.Stack,p.Policy,p.Apps,password,p.Dns,p.Mtu);
                        if(parent.HasExited || stop.WaitOne(0))return 3;
                        core.Start(Core.Box,config);
                        for(int i=0;i<100;i++){
                            if(stop.WaitOne(100) || !core.Alive || parent.HasExited)return 4;
                            if(!AdapterUp())continue;
                            if(stop.WaitOne(400) || !core.Alive || parent.HasExited)return 4;
                            if(!AdapterUp())continue;
                            ready.Set();
                            // A stopped Xray must not cause the TUN routes to be removed automatically.
                            while(!stop.WaitOne(250) && core.Alive && !parent.HasExited){}
                            return 0;
                        }
                        return 5;
                    }
                }
            }finally{done.Set();}
        }
    }
    public void Dispose(){
        if(stop==null)return;
        try{
            stop.Set();
            // Includes the timeout/startup case in which the helper has not signalled readiness yet.
            for(int i=0;i<25 && child!=null && done!=null && Alive;i++)done.WaitOne(100);
        }finally{
            stop.Dispose();stop=null;
            if(ready!=null){ready.Dispose();ready=null;}
            if(done!=null){done.Dispose();done=null;}
            if(child!=null){child.Dispose();child=null;}
        }
    }
}
sealed class Session : IDisposable {
    readonly Core x=new Core();
    internal IPAddress RemoteAddress {get;private set;}
    Tunnel tun;
    bool proxy;
    string endpoint;
    int localPort,statsPort;
    bool passwordVisible;
    string localPassword="";
    // Neither property attempts to verify connectivity to the remote server.
    public string LocalPassword {get{return passwordVisible && ListenerReady()?localPassword:"";}}
    public HttpWebRequest PrepareProbe(int target=0){
        if(!Alive)throw new Notice("Сеанс уже остановлен.","Session already stopped.");
        return ConnectionProbe.Build(localPort,localPassword,target);
    }
    bool lost;
    bool ListenerReady(){
        if(lost || localPort==0)return false;
        // A process being alive does not establish that it still owns the endpoint.
        for(int i=0;i<2 && x.Alive;i++)if(x.OwnsListener(localPort))return true;
        lost=true;
        localPassword="";
        return false;
    }
    public bool TunnelHeld {get{return tun!=null && tun.Alive && !ListenerReady();}}
    public bool Alive {get{return ListenerReady() && (tun==null||tun.Alive) && (!proxy||ProxyState.Owns(endpoint));}}
    static string Password(){
        var nonce=new byte[32];
        try{
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
            return Convert.ToBase64String(nonce).TrimEnd('=').Replace('+','-').Replace('/','_');
        }finally{Array.Clear(nonce,0,nonce.Length);}
    }
    static int FreeStatsPort(int proxyPort){
        for(int i=0;i<16;i++){
            var listener=new TcpListener(IPAddress.Loopback,0);
            try{
                listener.ExclusiveAddressUse=true;listener.Start();
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                if(port!=proxyPort)return port;
            }finally{listener.Stop();}
        }
        throw new Notice("Не удалось выделить порт статистики.","No local statistics port is available.");
    }
    internal string SampleTransfer(CancellationToken cancel=default(CancellationToken)){
        cancel.ThrowIfCancellationRequested();
        if(statsPort==0 || !Alive || !x.OwnsListener(statsPort))throw new InvalidOperationException("No live Xray stats endpoint.");
        string json=Core.QueryStats(Core.Xray,statsPort,cancel);
        // Never accept a response from a replacement listener after a core exit.
        cancel.ThrowIfCancellationRequested();
        if(!Alive || !x.OwnsListener(statsPort))throw new InvalidOperationException("Xray stats endpoint changed.");
        return json;
    }
    public void Start(Preferences p,Server server){
        if(tun!=null || proxy || x.Alive)throw new InvalidOperationException();
        if(p.Mode<0 || p.Mode>3 || p.Port<1024 || p.Port>65535)
            throw new Notice("Проверьте режим и локальный порт.","Check the connection mode and local port.");
        if(p.Mode==0 || p.Mode==1)ProxyState.Check();
        var listener=new TcpListener(IPAddress.Loopback,p.Port);
        try{listener.ExclusiveAddressUse=true;listener.Start();}catch(SocketException){throw new Notice("Локальный порт занят. Выберите другой порт.");}finally{listener.Stop();}
        Core.Verify(Core.Xray);
        if(p.Mode==0)Core.Verify(Core.Box);
        var address=NetworkTarget.Resolve(server.Host,p.Family,p.Lookup);
        string password=(p.Mode==0 || p.Mode==3)?Password():null;
        try{
            statsPort=FreeStatsPort(p.Port);
            x.Start(Core.Xray,Plans.Client(server,address.ToString(),p.Port,password,p,statsPort));
            x.WaitPort(p.Port);
            x.WaitPort(statsPort);
            endpoint="127.0.0.1:"+p.Port;
            if(p.Mode==1){
                ProxyState.Enable(endpoint);proxy=true;
            }else if(p.Mode==0){
                ProxyState.Check();tun=new Tunnel();tun.Start(p,address,password);
            }
            RemoteAddress=address;
            lost=false;localPort=p.Port;passwordVisible=p.Mode==3;localPassword=password??"";
        }catch{
            Dispose();throw;
        }
    }
    public void Dispose(){
        RemoteAddress=null;localPassword="";localPort=0;statsPort=0;passwordVisible=false;
        try{
            if(proxy){ProxyState.Restore();proxy=false;}
        }finally{
            try{if(tun!=null){tun.Dispose();tun=null;}}
            finally{x.Dispose();}
        }
    }
}
}
