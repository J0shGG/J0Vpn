// Run explicitly before an Android source build. No credentials or global installation.
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
const tools=JSON.parse(fs.readFileSync(new URL('./tools.json',import.meta.url),'utf8'));
const folder=path.resolve(process.argv[2]||path.join(process.env.LOCALAPPDATA,'J0VpnBuild','tools'));
fs.mkdirSync(folder,{recursive:true});
for (const {name,url,sha256} of tools) {
    if(!/^[a-z0-9.-]+$/.test(name)||!/^https:\/\//.test(url))throw Error('Invalid tool descriptor');
    const dest=path.join(folder,name);
    if(fs.existsSync(dest)){
        if(crypto.createHash('sha256').update(fs.readFileSync(dest)).digest('hex')!==sha256)
            throw Error('Remove the mismatched tool and retry: '+name);
        console.log('Verified '+name);
        continue;
    }
    const r=await fetch(url,{signal:AbortSignal.timeout(600000)});
    if(!r.ok||!r.url.startsWith('https://'))throw Error('Download failed for '+name);
    const bytes=name==='public-android.jar'?Buffer.from(await r.text(),'base64'):Buffer.from(await r.arrayBuffer());
    if(crypto.createHash('sha256').update(bytes).digest('hex')!==sha256)throw Error('Hash mismatch for '+name);
    fs.writeFileSync(dest,bytes,{flag:'wx'});
    console.log('Downloaded and verified '+name);
}
