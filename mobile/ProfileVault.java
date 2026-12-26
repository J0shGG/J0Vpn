package app.j0vpn;

import android.content.Context;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.AtomicFile;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.DataInputStream;
import java.security.KeyStore;
import java.security.GeneralSecurityException;
import java.util.Arrays;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/** No plaintext config files, Android backups or exported keys. */
final class ProfileVault {
    private static final String PROVIDER="AndroidKeyStore", ALIAS="app.j0vpn.settings.v1";
    private static final byte[] AAD={74,48,86,112,110,1};
    private static final int IV_LENGTH=12, MAX=6_500_000;
    private static SecretKey key(boolean create) throws Exception {
        KeyStore store=KeyStore.getInstance(PROVIDER);
        store.load(null);
        if(store.containsAlias(ALIAS))return (SecretKey)store.getKey(ALIAS,null);
        if(!create)throw new GeneralSecurityException("Key unavailable");
        KeyGenerator kg=KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES,PROVIDER);
        kg.init(new KeyGenParameterSpec.Builder(ALIAS,KeyProperties.PURPOSE_ENCRYPT|KeyProperties.PURPOSE_DECRYPT)
                .setKeySize(256).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setRandomizedEncryptionRequired(true).build());
        return kg.generateKey();
    }
    private static AtomicFile file(Context c){
        return new AtomicFile(new File(c.getNoBackupFilesDir(),"settings.dat"));
    }
    static byte[] read(Context c) throws Exception {
        AtomicFile f=file(c);
        try(FileInputStream source=f.openRead(); DataInputStream in=new DataInputStream(source)){
            long size=source.getChannel().size();
            if(size<IV_LENGTH+16||size>MAX)throw new IOException("Invalid snapshot length");
            byte[] iv=new byte[IV_LENGTH];
            in.readFully(iv);
            byte[] sealed=new byte[(int)size-IV_LENGTH];
            in.readFully(sealed);
            Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE,key(false),new GCMParameterSpec(128,iv));
            cipher.updateAAD(AAD);
            return cipher.doFinal(sealed);
        }catch(java.io.FileNotFoundException missing){
            if(f.getBaseFile().exists()||new File(f.getBaseFile().getPath()+".bak").exists())throw missing;
            return null;
        }
    }
    static void write(Context c,byte[] raw) throws Exception {
        if(raw.length==0 || raw.length>MAX-IV_LENGTH-16)throw new IOException("Invalid snapshot length");
        AtomicFile f=file(c);
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE,key(!f.getBaseFile().exists()));
        cipher.updateAAD(AAD);
        byte[] sealed=cipher.doFinal(raw),iv=cipher.getIV();
        if(iv==null || iv.length!=IV_LENGTH)throw new GeneralSecurityException("IV length");
        FileOutputStream out=f.startWrite();
        try{
            out.write(iv);
            out.write(sealed);
            out.getFD().sync();
            f.finishWrite(out);
        }catch(Exception e){
            f.failWrite(out);
            throw e;
        }finally{Arrays.fill(sealed,(byte)0);}
    }
}
