// Build host only. This class is never compiled into the phone app.
import com.android.apksig.ApkSigner;
import com.android.apksig.ApkVerifier;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.*;
import java.security.cert.X509Certificate;
import java.util.*;
import java.util.zip.*;

public final class ApkTool {
    private static void entry(ZipOutputStream zip,ByteArrayOutputStream data,String name,byte[] content,boolean stored) throws IOException {
        if (name.startsWith("/") || name.contains("\\") || name.contains(".."))throw new IOException("Unexpected entry");
        ZipEntry e=new ZipEntry(name);
        e.setTime(1_704_067_200_000L);
        if(stored){
            CRC32 crc=new CRC32();crc.update(content);
            e.setSize(content.length);e.setCompressedSize(content.length);
            e.setMethod(ZipEntry.STORED);e.setCrc(crc.getValue());
            int start=data.size()+30+name.getBytes(StandardCharsets.UTF_8).length;
            if(start%4!=0){
                int pad=(4-((start+6)%4))%4;
                byte[] extra=new byte[6+pad];
                extra[0]=0x35;extra[1]=(byte)0xd9;extra[2]=(byte)(2+pad);extra[4]=4;
                e.setExtra(extra);
            }
        }
        zip.putNextEntry(e);
        if(stored&&data.size()%4!=0)throw new IOException("Unaligned "+name);
        zip.write(content);zip.closeEntry();
    }
    private static void pack(Path work,Path libs,String variant) throws Exception {
        List<String> abis=switch(variant){
            case "universal" -> List.of("arm64-v8a","armeabi-v7a","x86_64","x86");
            case "arm64-v8a","armeabi-v7a","x86_64","x86" -> List.of(variant);
            default -> throw new IllegalArgumentException("Invalid Android ABI");
        };
        ByteArrayOutputStream data=new ByteArrayOutputStream();
        try(ZipFile base=new ZipFile(work.resolve("base.apk").toFile());
            ZipOutputStream zip=new ZipOutputStream(data)){
            zip.setLevel(8);
            for(ZipEntry e:Collections.list(base.entries())){
                String name=e.getName();
                if(e.isDirectory())continue;
                if(!name.equals("AndroidManifest.xml")&&!name.equals("resources.arsc")&&!name.startsWith("res/")&&!name.startsWith("assets/"))
                    throw new IOException("Unexpected resource");
                try(InputStream input=base.getInputStream(e)){
                    entry(zip,data,name,input.readAllBytes(),true);
                }
            }
            entry(zip,data,"classes.dex",Files.readAllBytes(work.resolve("dex/classes.dex")),false);
            for(String abi:abis){
                byte[] lib=Files.readAllBytes(libs.resolve(abi).resolve("libgojni.so"));
                if(lib.length<10000 || lib[0]!=127||lib[1]!='E'||lib[2]!='L'||lib[3]!='F')throw new IOException("Invalid JNI library");
                entry(zip,data,"lib/"+abi+"/libgojni.so",lib,false);
            }
        }
        Files.write(work.resolve("unsigned.apk"),data.toByteArray());
    }
    private static String fingerprint(X509Certificate certificate) throws Exception {
        return HexFormat.of().withUpperCase().formatHex(MessageDigest.getInstance("SHA-256").digest(certificate.getEncoded()));
    }
    private static void verify(File file,String expected) throws Exception {
        ApkVerifier.Result result=new ApkVerifier.Builder(file).setMinCheckedPlatformVersion(24).build().verify();
        if(!result.isVerified()||!result.isVerifiedUsingV2Scheme()||!result.isVerifiedUsingV3Scheme()||result.getSignerCertificates().size()!=1)
            throw new GeneralSecurityException("APK signature verification failed "+result.getErrors()+" V2="+result.isVerifiedUsingV2Scheme()+" V3="+result.isVerifiedUsingV3Scheme()+" signers="+result.getSignerCertificates().size());
        String actual=fingerprint(result.getSignerCertificates().get(0));
        if(expected!=null&&!actual.equalsIgnoreCase(expected))throw new GeneralSecurityException("Unexpected signer");
        System.out.println("Verified APK v2 + v3, signing certificate SHA-256 "+actual);
        for(Object warning:result.getWarnings())System.out.println("Warning: "+warning);
    }
    public static void main(String[] args) throws Exception {
        if(args.length>=2&&args[0].equals("verify")){
            verify(new File(args[1]),args.length>2?args[2]:null);return;
        }
        if(args.length!=5)throw new IllegalArgumentException("work libs variant keystore output");
        Path work=Path.of(args[0]);
        pack(work,Path.of(args[1]),args[2]);
        char[] pass=new BufferedReader(new InputStreamReader(System.in,StandardCharsets.US_ASCII)).readLine().toCharArray();
        KeyStore store=KeyStore.getInstance("PKCS12");
        X509Certificate cert;
        PrivateKey key;
        try(InputStream in=Files.newInputStream(Path.of(args[3]))){
            store.load(in,pass);
            cert=(X509Certificate)store.getCertificate("j0vpn");
            key=(PrivateKey)store.getKey("j0vpn",pass);
        }finally{Arrays.fill(pass,'\0');}
        var signer=new ApkSigner.SignerConfig.Builder("J0Vpn",key,List.of(cert)).build();
        var output=new File(args[4]);
        new ApkSigner.Builder(List.of(signer)).setInputApk(work.resolve("unsigned.apk").toFile())
            .setOutputApk(output).setMinSdkVersion(28).setV1SigningEnabled(false)
            .setV2SigningEnabled(true).setV3SigningEnabled(true).setV4SigningEnabled(false)
            .setDebuggableApkPermitted(false).build().sign();
        verify(output,fingerprint(cert));
    }
}
