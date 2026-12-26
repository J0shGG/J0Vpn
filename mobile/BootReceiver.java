package app.j0vpn;

import android.content.BroadcastReceiver;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.net.VpnService;

/** Android stores the opt-in on the receiver itself, independently of profile storage. */
public final class BootReceiver extends BroadcastReceiver {
    static boolean enabled(Context context){
        return context.getPackageManager().getComponentEnabledSetting(new ComponentName(context,BootReceiver.class))
                ==PackageManager.COMPONENT_ENABLED_STATE_ENABLED;
    }
    static void enable(Context context,boolean on){
        context.getPackageManager().setComponentEnabledSetting(new ComponentName(context,BootReceiver.class),
                on?PackageManager.COMPONENT_ENABLED_STATE_ENABLED:PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
                PackageManager.DONT_KILL_APP);
    }
    @Override public void onReceive(Context context,Intent intent){
        if(intent==null || !Intent.ACTION_BOOT_COMPLETED.equals(intent.getAction()))return;
        Context app=context.getApplicationContext();
        PendingResult result=goAsync();
        new Thread(()->{
            try{
                if(!enabled(app)||!Settings.load(app).readyForBoot())return;
                ConnectivityManager cm=app.getSystemService(ConnectivityManager.class);
                NetworkCapabilities network=cm.getNetworkCapabilities(cm.getActiveNetwork());
                if(network!=null && network.hasTransport(NetworkCapabilities.TRANSPORT_VPN))return;
                if(VpnService.prepare(app)!=null)return;
                if(enabled(app) && VpnController.state==VpnController.OFF)
                    app.startForegroundService(new Intent(app,VpnController.class).setAction(VpnController.START));
            }catch(Exception unavailable){
                // Never prompt, log profile data or retry a denied launch.
            }finally{result.finish();}
        },"J0Vpn-boot").start();
    }
}
