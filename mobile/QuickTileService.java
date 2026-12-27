package app.j0vpn;

import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.graphics.drawable.Icon;
import android.net.VpnService;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.service.quicksettings.Tile;
import android.service.quicksettings.TileService;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** A thin quick-settings entry point. Starts share MainActivity's consent flow. */
public final class QuickTileService extends TileService {
    static final String EXTRA_QUICK_CONNECT="app.j0vpn.extra.QUICK_CONNECT";
    private static final ExecutorService IO=Executors.newSingleThreadExecutor(r->{
        Thread thread=new Thread(r,"J0Vpn-tile");thread.setDaemon(true);return thread;
    });
    private static volatile boolean selecting;
    private final Handler main=new Handler(Looper.getMainLooper());
    private boolean listening;
    private long generation;

    static void refresh(Context context){
        try{TileService.requestListeningState(context,new ComponentName(context,QuickTileService.class));}
        catch(RuntimeException ignored){}
    }
    static void selecting(Context context,boolean active){
        selecting=active;refresh(context);
    }
    private boolean english(){return !"ru".equals(Locale.getDefault().getLanguage());}
    private String text(String ru,String en){return english()?en:ru;}

    @Override public void onStartListening(){
        super.onStartListening();listening=true;
        final long token=++generation;
        IO.execute(()->{
            Settings settings;
            try{settings=Settings.load(this);}catch(Exception unavailable){settings=null;}
            Settings loaded=settings;
            main.post(()->{if(listening && token==generation)render(loaded);});
        });
    }
    @Override public void onStopListening(){
        listening=false;++generation;super.onStopListening();
    }
    @Override public void onDestroy(){
        listening=false;++generation;super.onDestroy();
    }
    private void render(Settings settings){
        Tile tile=getQsTile();if(tile==null)return;
        int state=VpnController.state;
        String subtitle;
        if(selecting){
            tile.setState(Tile.STATE_ACTIVE);subtitle=text("Выбор сервера…","Selecting a server…");
        }else if(state==VpnController.CONNECTING){
            tile.setState(Tile.STATE_ACTIVE);subtitle=text("Подключение…","Connecting…");
        }else if(state==VpnController.UP || state==VpnController.PAUSED){
            tile.setState(Tile.STATE_ACTIVE);
            if(state==VpnController.PAUSED)subtitle=text("Пауза · нажмите, чтобы отключить","Paused · tap to disconnect");
            else if(!VpnController.currentName.isEmpty())subtitle=VpnController.currentName;
            else subtitle=VpnController.proxyMode?text("Системный прокси активен","System proxy active"):text("VPN активен","VPN active");
        }else if(state==VpnController.ERROR){
            tile.setState(Tile.STATE_INACTIVE);subtitle=text("Ошибка · нажмите, чтобы повторить","Error · tap to retry");
        }else if(settings==null){
            tile.setState(Tile.STATE_UNAVAILABLE);subtitle=text("Откройте J0Vpn","Open J0Vpn");
        }else if(QuickConnect.candidates(settings).isEmpty()){
            tile.setState(Tile.STATE_UNAVAILABLE);subtitle=text("Выберите сервер в приложении","Choose a server in J0Vpn");
        }else{
            tile.setState(Tile.STATE_INACTIVE);
            if(VpnService.prepare(this)!=null)subtitle=text("Нажмите для разрешения VPN","Tap to grant VPN access");
            else if(settings.quickMode==QuickConnect.BEST_ALL)subtitle=text("Лучший из всех","Fastest of all");
            else if(settings.quickMode==QuickConnect.BEST_SELECTED)subtitle=text("Лучший из выбранных","Fastest of selected");
            else{
                int index=QuickConnect.specificIndex(settings);
                subtitle=NotificationUi.label(settings.profiles.get(index).name,english());
            }
        }
        tile.setLabel("J0Vpn");
        tile.setIcon(Icon.createWithResource(this,R.drawable.ic_stat));
        if(Build.VERSION.SDK_INT>=29)tile.setSubtitle(subtitle);
        else tile.setContentDescription("J0Vpn, "+subtitle);
        tile.updateTile();
    }
    @Override public void onClick(){
        super.onClick();
        int state=VpnController.state;
        if(state==VpnController.UP || state==VpnController.CONNECTING || state==VpnController.PAUSED){
            VpnController.command(this,VpnController.STOP,VpnController.proxyMode);
            return;
        }
        Intent open=new Intent(this,MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_SINGLE_TOP)
                .putExtra(EXTRA_QUICK_CONNECT,true);
        try{startActivityAndCollapse(open);}catch(RuntimeException unavailable){
            // A later tile tap can retry; no service is started without the shared flow.
        }
    }
}
