using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace J0Vpn {
static partial class Tests {
    // Generate a new test pair in memory. Do not pass keys as process arguments,
    // persist a configuration, or include core output in test failure messages.
    static void FreshRealityPair(out string privateKey,out string publicKey){
        Core.Verify(Core.Xray);
        var info=new ProcessStartInfo(Core.Xray,"x25519"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            WorkingDirectory=Environment.SystemDirectory
        };
        using(var proc=Process.Start(info)){
            Task<string> text=proc.StandardOutput.ReadToEndAsync();
            proc.BeginErrorReadLine();
            if(!proc.WaitForExit(6000)){proc.Kill();throw new TimeoutException("Test key generation");}
            Check(proc.ExitCode==0,"Local REALITY test key generation failed");
            privateKey=Regex.Match(text.Result,@"(?im)^private\s*key:\s*([A-Za-z0-9_-]{43})\s*$").Groups[1].Value;
            publicKey=Regex.Match(text.Result,@"(?im)^(?:password(?:\s*\(public\s*key\))?|public\s*key):\s*([A-Za-z0-9_-]{43})\s*$").Groups[1].Value;
            Check(privateKey.Length==43 && publicKey.Length==43 && privateKey!=publicKey,"Missing local REALITY test keys");
        }
    }

    static void RealityRoundTrip(){
        string privateKey,publicKey;
        FreshRealityPair(out privateKey,out publicKey);
        int targetPort=Port(),serverPort=Port();
        while(serverPort==targetPort)serverPort=Port();
        string id=Guid.NewGuid().ToString();
        string sid=Guid.NewGuid().ToString("N").Substring(0,16);
        // A single temporary server provides both localhost TLS and the VLESS endpoint.
        // Neither inbound has an outbound capable of reaching any network destination.
        var target=new {
            tag="test-tls",listen="127.0.0.1",port=targetPort,protocol="vless",
            settings=new {clients=new[]{new {id=Guid.NewGuid().ToString()}},decryption="none"},
            streamSettings=new {network="tcp",security="tls",
                tlsSettings=new {minVersion="1.3",alpn=new[]{"h2","http/1.1"},certificates=new[]{TestCertificate()}}}
        };
        var relay=new {
            tag="test-relay",listen="127.0.0.1",port=serverPort,protocol="vless",
            settings=new {clients=new[]{new {id=id,flow="xtls-rprx-vision"}},decryption="none"},
            streamSettings=new {network="tcp",security="reality",
                realitySettings=new {target="127.0.0.1:"+targetPort,serverNames=new[]{"localhost"},
                    privateKey=privateKey,shortIds=new[]{sid}}}
        };
        var config=new {log=new {loglevel="none"},inbounds=new object[]{target,relay},
            routing=new {rules=new[]{new {type="field",inboundTag=new[]{"test-relay"},ip=new[]{"127.0.0.1/32"},port="9090",outboundTag="local"}}},
            outbounds=new object[]{new {protocol="blackhole",tag="deny"},new {protocol="blackhole",tag="local",settings=new {response=new {type="http"}}}}};
        var profile=new Server("vless://"+id+"@127.0.0.1:"+serverPort+
            "?security=reality&type=tcp&flow=xtls-rprx-vision&sni=localhost&pbk="+publicKey+"&sid="+sid);
        using(var server=new Core())using(var client=new Core()){
            server.Start(Core.Xray,Codec.Write(config));
            server.WaitPort(targetPort);
            server.WaitPort(serverPort);
            int local=Port();
            client.Start(Core.Xray,Plans.Xray(profile.Outbound("127.0.0.1"),local));
            client.WaitPort(local);
            RelayResponse(local,false);
            RelayResponse(local,true);
        }
    }
}
}
