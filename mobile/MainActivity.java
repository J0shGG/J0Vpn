package app.j0vpn;

import android.Manifest;
import android.app.Activity;
import android.app.Dialog;
import android.app.NotificationManager;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.content.res.Configuration;
import android.net.Uri;
import android.net.VpnService;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.text.method.PasswordTransformationMethod;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.inputmethod.EditorInfo;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;
import java.text.Collator;
import java.util.ArrayList;

import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import static app.j0vpn.PhoneUi.*;
import static app.j0vpn.VpnController.*;

public final class MainActivity extends Activity {
    private static final int REQUEST_VPN=31,REQUEST_NOTIFICATIONS=32;
    private static final String[] RESOLVERS={"Cloudflare","Quad9","Google"};
    private static final int[] MTUS={1280,1400,1500};
    // Keep storage and network operations ordered across activity recreation.
    private static final ExecutorService IO=Executors.newSingleThreadExecutor();
    private static final ExecutorService PINGS=Executors.newFixedThreadPool(4);
    private static final ExecutorService UPDATES=Executors.newSingleThreadExecutor();
    private final java.util.Map<String,Integer> latencies=new java.util.HashMap<>();
    java.util.function.ToIntFunction<Profile> measureLatency=CoreEngine::probe;
    interface UpdateFetcher {UpdateChecker.Release fetch(String current) throws Exception;}
    static volatile UpdateFetcher updateFetcher=UpdateChecker::fetch;
    static volatile UpdateChecker.Release pendingUpdate;
    static boolean updateRequested;
    static String updateOffered="";
    private static String target(Profile p){
        return p.host+"|"+p.port+("hysteria2".equals(p.protocol)?"|icmp":"|tcp");
    }
    private String pingLabel(Profile p){
        Integer ms=latencies.get(target(p));
        return ms==null?"":ms<0?tr("Нет ответа","No reply"):ms+tr(" мс"," ms");
    }
    private final Handler main=new Handler(Looper.getMainLooper());
    private PhoneUi ui;
    private Settings config;
    private boolean busy,asked,visible,english;
    private String pending;
    private boolean awaiting;
    private long waitUntil;
    private int lastState=-1,previousState;
    private String feedback="";
    private Dialog current;
    private ScrollView scroll;
    private LinearLayout board,preferences,vpnFields,quickPanel;
    private Button simple,advanced,vpn,proxy,reveal;
    private TextView scope,password;
    private long revealUntil;
    private Button addServer,lang,connect,pause,refresh,manage;
    private TextView status,timer,transfer,endpoint,detail,note,warnings;
    private PhoneUi.Power power;
    private PhoneUi.Setting server,rule,applications,dnsRow,mtuRow,fragmentRow,bootRow,quickModeRow,quickServersRow;
    private boolean startOnBoot,quickConnect,quickProbing;
    private long quickGeneration;
    private List<java.util.concurrent.Future<?>> quickJobs;
    private final Runnable tick=new Runnable(){
        public void run(){
            if(!visible)return;
            update();
            main.postDelayed(this,1000);
        }
    };
    private String tr(String ru,String en){return english?en:ru;}
    private String cancel(){return tr("Отмена","Cancel");}
    private String save(){return tr("Сохранить","Save");}
    private boolean alive(){return !isDestroyed() && !isFinishing();}
    private boolean running(){return state==UP || state==CONNECTING || state==PAUSED;}
    private boolean editable(){return config!=null && !running() && !awaiting && !busy;}
    private Profile selected(){return config==null?null:config.selectedProfile();}
    private boolean hasSub(){return config!=null && !TextUtils.isEmpty(config.subscription);}
    private String[] rules(){
        return new String[]{tr("Все приложения","All apps"),tr("Только выбранные","Selected apps only"),tr("Кроме выбранных","All except selected")};
    }
    private String[] fragments(){return new String[]{tr("Выключена","Off"),tr("Две части","Two parts"),tr("Четыре части","Four parts")};}
    private String profileInfo(Profile p){
        return (p.protocol+"  /  "+p.transport+"  /  "+p.security).toUpperCase(Locale.ROOT);
    }
    @Override public void onCreate(Bundle saved){
        super.onCreate(saved);
        requestWindowFeature(Window.FEATURE_NO_TITLE);
        english=!"ru".equals(Locale.getDefault().getLanguage());
        ui=new PhoneUi(this);
        quickConnect=getIntent().getBooleanExtra(QuickTileService.EXTRA_QUICK_CONNECT,false);
        if(saved!=null){
            pending=saved.getString("pending");
            awaiting=pending!=null;
            asked=saved.getBoolean("asked");
        }
        busy=true;
        build();
        load();
        checkForUpdate();
    }
    @Override protected void onSaveInstanceState(Bundle out){
        super.onSaveInstanceState(out);
        out.putString("pending",pending);
        out.putBoolean("asked",asked);
    }
    @Override protected void onNewIntent(Intent intent){
        super.onNewIntent(intent);setIntent(intent);
        if(intent.getBooleanExtra(QuickTileService.EXTRA_QUICK_CONNECT,false)){
            quickConnect=true;
            if(config!=null && !busy && visible)beginQuickConnect();
        }
    }
    @Override protected void onResume(){
        super.onResume();visible=true;startOnBoot=BootReceiver.enabled(this);
        main.removeCallbacks(tick);tick.run();
        if(quickConnect && config!=null && !busy)beginQuickConnect();
    }
    @Override protected void onPause(){
        visible=false;hidePassword();main.removeCallbacks(tick);cancelQuickProbe();super.onPause();
    }
    @Override protected void onDestroy(){
        cancelQuickProbe();
        if(current!=null)current.dismiss();
        main.removeCallbacksAndMessages(null);super.onDestroy();
    }
    @Override public void onConfigurationChanged(Configuration c){
        super.onConfigurationChanged(c);
        if(scroll!=null)scroll.requestLayout();
        if(current!=null && current.isShowing())
            current.getWindow().setLayout(Math.min(ui.dp(490),getResources().getDisplayMetrics().widthPixels-ui.dp(28)),WRAP);
    }
    @Override public boolean onKeyShortcut(int key,KeyEvent e){
        if(key==KeyEvent.KEYCODE_R && e.isCtrlPressed() && editable() && hasSub() && current==null){
            refreshProfiles();return true;
        }
        return super.onKeyShortcut(key,e);
    }
    private void show(PhoneUi.Sheet sheet){
        if(!alive())return;
        if(current!=null && current!=sheet.dialog)current.dismiss();
        current=sheet.dialog;
        sheet.dialog.setOnDismissListener(d->{if(current==d)current=null;});
        sheet.show();
    }
    private void tell(String text){feedback=text;update();}
    private void popup(String msg){Toast.makeText(this,msg,Toast.LENGTH_LONG).show();}
    private void confirm(String title,String message,String action,Runnable run){
        PhoneUi.Sheet sheet=ui.new Sheet(title);
        ui.add(sheet.body,ui.text(message,15,GRAY,false),14);
        sheet.action(cancel(),false,sheet::close);
        sheet.action(action,true,()->{sheet.close();run.run();});
        show(sheet);
    }
    private void load(){
        busy=true;update();
        Context app=getApplicationContext();
        IO.execute(()->{
            try{
                Settings s=Settings.load(app);
                if(s==null)throw new IllegalStateException();
                main.post(()->{
                    if(!alive())return;
                    config=s;busy=false;english=s.english;feedback="";
                    build();
                    if(quickConnect)beginQuickConnect();
                    else if(approved && pending!=null)sendPending();
                });
            }catch(Exception e){
                main.post(()->{
                    if(!alive())return;
                    config=null;busy=false;pending=null;awaiting=false;
                    tell(tr("Не удалось открыть хранилище. Данные не изменены. Повторите попытку.",
                            "Could not open storage. Your data has not been changed. Try again."));
                });
            }
        });
    }

    private void checkForUpdate(){
        if(updateRequested)return;
        updateRequested=true;
        final String current;
        try{current=getPackageManager().getPackageInfo(getPackageName(),0).versionName;}
        catch(Exception unavailable){return;}
        final UpdateFetcher fetcher=updateFetcher;
        UPDATES.execute(()->{
            UpdateChecker.Release found=null;
            try{found=fetcher.fetch(current);}catch(Exception|LinkageError ignored){}
            if(found!=null)pendingUpdate=found;
            main.post(()->{if(alive())offerUpdate();});
        });
    }
    private void offerUpdate(){
        final UpdateChecker.Release release=pendingUpdate;
        if(release==null || busy || !visible || !alive() || current!=null || release.tag.equals(updateOffered))return;
        updateOffered=release.tag;
        PhoneUi.Sheet sheet=ui.new Sheet(tr("Доступна версия "+release.version,"Version "+release.version+" available"));
        ui.add(sheet.body,ui.text(tr("Новая версия J0Vpn доступна на GitHub. Открыть страницу релиза в браузере? APK не скачивается автоматически.",
                "A new J0Vpn release is available on GitHub. Open its release page in a browser? The APK is not downloaded automatically."),15,GRAY,false),14);
        sheet.action(tr("Позже","Later"),false,sheet::close);
        sheet.action(tr("Обновить","Update"),true,()->{
            sheet.close();
            try{startActivity(new Intent(Intent.ACTION_VIEW,Uri.parse(release.page)).addCategory(Intent.CATEGORY_BROWSABLE));}
            catch(RuntimeException unavailable){popup(tr("Не удалось открыть браузер.","Could not open a browser."));}
        });
        show(sheet);
    }

    private interface Edit {int apply(Settings next) throws Exception;}
    private void saveEdit(Edit edit,boolean importing){saveEdit(edit,importing,false);}
    private void saveEdit(Edit edit,boolean importing,boolean quiet){saveEdit(edit,importing,quiet,null);}
    private void saveEdit(Edit edit,boolean importing,boolean quiet,Runnable success){
        if(!editable())return;
        busy=true;
        // Mode switches keep the current layout and controls steady until the save completes.
        if(!quiet){
            feedback=importing?tr("Загрузка серверов…","Loading servers…"):tr("Сохранение…","Saving…");
            update();
        }
        Context app=getApplicationContext();
        IO.execute(()->{
            try{
                Settings next=Settings.load(app);
                if(next==null)throw new IllegalStateException();
                int skipped=edit.apply(next);
                Profile p=next.selectedProfile();
                if(p==null || !p.canFragment())next.fragment=0;
                if(running())throw new IllegalStateException();
                next.save(app);
                main.post(()->{
                    if(!alive())return;
                    boolean changeLanguage=english!=next.english;
                    if(importing||config.profiles.size()!=next.profiles.size())latencies.clear();
                    config=next;busy=false;english=next.english;
                    feedback=importing?tr("Серверов в списке: ","Servers: ")+config.profiles.size()+
                        tr(". Пропущено: ",". Skipped: ")+skipped:"";
                    if(changeLanguage)build();else update();
                    QuickTileService.refresh(this);
                    if(success!=null)success.run();
                    if(quickConnect && !busy)beginQuickConnect();
                });
            }catch(Exception e){
                main.post(()->{
                    if(!alive())return;
                    busy=false;
                    String problem=importing?tr("Не удалось импортировать. Проверьте ссылку, формат и соединение. Старые серверы сохранены.",
                        "Import failed. Check your link, format and network. Your previous servers were kept."):
                        tr("Не удалось сохранить настройки. Повторите попытку.","Unable to save settings. Please try again.");
                    tell(problem);popup(problem);
                });
            }
        });
    }
    private TextView central(LinearLayout parent,String value,int size,int color,boolean bold,int top){
        TextView t=ui.add(parent,ui.text(value,size,color,bold),top);
        t.setGravity(Gravity.CENTER);
        return t;
    }
    private PhoneUi.Setting setting(LinearLayout parent,String name,Runnable action){
        PhoneUi.Setting row=ui.new Setting(name,action);
        return ui.add(parent,row,0);
    }
    private void hidePassword(){
        revealUntil=0;
        if(password!=null){password.setText("");display(password,false);}
    }
    private void switchOption(boolean level,boolean value){
        if(!editable() || (level?config.advanced:config.proxy)==value)return;
        saveEdit(s->{
            if(level){
                s.advanced=value;
                if(!value && s.proxy)s.policy=0;
            }else{
                s.proxy=value;
                if(value && !s.advanced)s.policy=0;
            }
            return 0;
        },false,true);
    }
    private void highlight(Button b,boolean active){
        if(b.isSelected()==active)return;
        b.setSelected(active);
        b.setTextColor(active?PAPER:WHITE);
        ui.touch(b,active?WHITE:FIELD,12);
    }
    private void build(){
        scroll=new ScrollView(this);
        scroll.setSaveEnabled(false);
        scroll.setClipToPadding(false);
        FrameLayout center=new FrameLayout(this);
        scroll.addView(center,new FrameLayout.LayoutParams(MATCH,WRAP));
        board=ui.box(false);
        board.setPadding(ui.dp(16),ui.dp(14),ui.dp(16),ui.dp(26));
        center.addView(board,new FrameLayout.LayoutParams(MATCH,WRAP,Gravity.CENTER_HORIZONTAL));
        center.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int width=Math.min(r-l,ui.dp(560));
            if(width>0 && board.getLayoutParams().width!=width){
                board.getLayoutParams().width=width;
                board.requestLayout();
            }
        });
        LinearLayout header=ui.add(board,ui.box(true),0);
        header.addView(new PhoneUi.Brand(this),ui.dp(33),ui.dp(33));
        TextView brand=ui.text("J0Vpn",23,WHITE,true);
        brand.setAccessibilityHeading(true);
        ui.flex(header,brand,9);
        lang=ui.button(english?"RU":"EN",false,()->saveEdit(s->{s.english=!s.english;return 0;},false));
        lang.setContentDescription(english?"Переключить на русский":"Switch to English");
        header.addView(lang);
        addServer=ui.button("＋",true,this::importSheet);
        addServer.setTextSize(21);
        addServer.setContentDescription(tr("Добавить сервер","Add server"));
        LinearLayout.LayoutParams plus=new LinearLayout.LayoutParams(ui.dp(48),ui.dp(48));
        plus.setMarginStart(ui.dp(9));addServer.setPadding(0,0,0,0);header.addView(addServer,plus);

        LinearLayout hero=ui.panel(board);
        status=central(hero,"",23,WHITE,true,4);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        timer=central(hero,"00:00:00",14,GRAY,false,6);
        timer.setTypeface(android.graphics.Typeface.MONOSPACE);
        transfer=central(hero,"",13,GRAY,false,6);
        transfer.setTypeface(android.graphics.Typeface.MONOSPACE);
        power=new PhoneUi.Power(this,()->{if(state==PAUSED)pauseOrResume();else toggle();});
        int size=ui.dp(212);
        LinearLayout.LayoutParams circle=new LinearLayout.LayoutParams(size,size);
        circle.gravity=Gravity.CENTER_HORIZONTAL;circle.topMargin=ui.dp(12);hero.addView(power,circle);
        endpoint=central(hero,"",17,WHITE,true,10);
        endpoint.setMaxLines(2);endpoint.setEllipsize(TextUtils.TruncateAt.END);
        detail=central(hero,"",12,GRAY,false,5);
        LinearLayout actions=ui.add(hero,ui.box(true),14);
        connect=ui.button("",true,this::toggle);
        pause=ui.button("",false,this::pauseOrResume);
        ui.flex(actions,connect,0);ui.flex(actions,pause,8);
        note=central(board,"",14,GRAY,false,10);
        note.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        warnings=ui.add(board,ui.text("",13,GRAY,false),9);
        preferences=ui.panel(board);
        LinearLayout level=ui.add(preferences,ui.box(true),0);
        simple=ui.button(tr("Простой","Simple"),false,()->switchOption(true,false));
        advanced=ui.button(tr("Продвинутый","Advanced"),false,()->switchOption(true,true));
        ui.flex(level,simple,0);ui.flex(level,advanced,6);
        ui.add(preferences,ui.heading(tr("Подключение","Connection")),15);
        LinearLayout modes=ui.add(preferences,ui.box(true),10);
        vpn=ui.button("VPN",false,()->switchOption(false,false));
        proxy=ui.button(tr("Прокси","Proxy"),false,()->switchOption(false,true));
        ui.flex(modes,vpn,0);ui.flex(modes,proxy,6);
        scope=ui.add(preferences,ui.text("",13,GRAY,false),10);
        reveal=ui.add(preferences,ui.button("",false,()->{
            if(revealUntil==0)revealUntil=SystemClock.elapsedRealtime()+20000;
            else hidePassword();
            update();
        }),8);
        password=central(preferences,"",15,WHITE,true,8);
        password.setSaveEnabled(false);
        password.setTypeface(android.graphics.Typeface.MONOSPACE);
        server=setting(preferences,tr("Сервер и пинг","Server and ping"),this::pickServer);
        LinearLayout tools=ui.add(preferences,ui.box(true),3);
        manage=ui.button(tr("Управление","Manage"),false,this::manageProfiles);
        refresh=ui.button(tr("Обновить","Refresh"),false,this::refreshProfiles);
        ui.flex(tools,manage,0);ui.flex(tools,refresh,8);
        vpnFields=ui.add(preferences,ui.box(false),0);
        rule=setting(vpnFields,tr("Через VPN","Route through VPN"),this::chooseRule);
        applications=setting(vpnFields,tr("Приложения","Applications"),this::pickApplications);
        ui.line(vpnFields);
        dnsRow=setting(vpnFields,tr("DNS через VPN","DNS through VPN"),()->choose("DNS",RESOLVERS,config.dns,
                tr("Сервер для DNS-запросов внутри туннеля.","Resolver for DNS queries inside the tunnel."),n->saveEdit(s->{s.dns=n;return 0;},false)));
        ui.line(vpnFields);
        mtuRow=setting(vpnFields,"MTU",this::chooseMtu);
        ui.line(vpnFields);
        fragmentRow=setting(preferences,tr("Фрагментация TLS","TLS fragmentation"),this::chooseFragment);
        quickPanel=ui.panel(board);
        quickModeRow=setting(quickPanel,tr("Быстрое подключение","Quick connect"),this::chooseQuickMode);
        quickServersRow=setting(quickPanel,"",this::pickQuickTarget);
        bootRow=ui.add(ui.panel(board),ui.new Setting(tr("Автозапуск VPN","VPN startup"),this::chooseStartup),0);
        central(board,"J0Vpn  ·  0.3.8",12,0xff999999,false,17);
        ui.install(scroll);update();
    }
    private static void set(TextView target,String value){
        if(!TextUtils.equals(target.getText(),value))target.setText(value);
    }
    private static void display(View v,boolean yes){v.setVisibility(yes?View.VISIBLE:View.GONE);}
    private boolean notificationAccess(){
        return (Build.VERSION.SDK_INT<33 || checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)==PackageManager.PERMISSION_GRANTED)
            && getSystemService(NotificationManager.class).areNotificationsEnabled();
    }
    private boolean channelVisible(){
        try{return NotificationUi.visible(this);}catch(RuntimeException e){return false;}
    }
    private void update(){
        if(status==null)return;
        int now=state;
        if(waitUntil!=0 && (now!=previousState || SystemClock.elapsedRealtime()>=waitUntil)){
            awaiting=false;waitUntil=0;
        }
        if(lastState!=now){
            lastState=now;
            if(now==UP || now==PAUSED || now==CONNECTING)feedback="";
        }
        Profile p=selected();
        boolean live=running(),has=p!=null;
        String stateLabel=now==UP?tr("Подключено","Connected"):now==PAUSED?tr("Пауза","Paused"):
            now==CONNECTING?tr("Подключение…","Connecting…"):now==ERROR?tr("Ошибка подключения","Connection error"):
            tr("Отключено","Disconnected");
        set(status,stateLabel);
        long seconds=live && since>0?Math.max(0,SystemClock.elapsedRealtime()-since)/1000:0;
        String elapsed=String.format(Locale.ROOT,"%02d:%02d:%02d",seconds/3600,seconds%3600/60,seconds%60);
        String kind=has && "hysteria2".equalsIgnoreCase(p.protocol)?"ICMP":"TCP";
        set(timer,elapsed+(now==UP?"  ·  "+tr("Пинг ","Ping ")+kind+" "+(ping>=0?ping+tr(" мс"," ms"):"—"):""));
        String speed=now==UP?TransferStats.label(rxSpeed,txSpeed,english):"";
        set(transfer,speed);
        transfer.setContentDescription(now==UP?tr("Сетевой трафик приложения: ","App network traffic: ")+speed:"");
        display(transfer,now==UP);
        set(endpoint,live && !TextUtils.isEmpty(currentName)?currentName:
                has?p.name:tr("Сервер не выбран","No server selected"));
        String mode=(live?proxyMode:config!=null && config.proxy)?tr("Прокси","Proxy"):"VPN";
        set(detail,config!=null && config.advanced && has?mode+"  ·  "+profileInfo(p):mode);
        String action=live?(now==CONNECTING?cancel():tr("Отключить","Disconnect")):
                config==null?(busy?tr("Загрузка…","Loading…"):tr("Повторить","Try again")):
                has?tr("Подключить","Connect"):tr("Добавить сервер","Add server");
        set(connect,action);power.mode(now==PAUSED?tr("Продолжить","Resume"):action,live,now==PAUSED);
        set(pause,now==PAUSED?tr("Продолжить","Resume"):tr("Пауза","Pause"));
        display(pause,now==UP || now==PAUSED);
        ui.enable(power,!busy && !awaiting);ui.enable(connect,!busy && !awaiting);ui.enable(pause,!busy && !awaiting);
        String msg=feedback;
        if(msg.isEmpty() && now==ERROR)msg=(TextUtils.isEmpty(message)?
                tr("Проверьте сервер и доступ к сети.","Check the selected server and your network."):message)+
                tr(" Подключение отключено, возможен прямой доступ."," The connection is off. Direct network access is possible.");
        if(msg.isEmpty() && (now==UP || now==PAUSED))
            msg=proxyMode?tr("На паузе системный прокси отключается, возможен прямой доступ. При возобновлении пароль изменится.",
                    "Pausing turns off the system proxy. Direct network access is possible. The password changes when you resume."):
                    tr("Пауза отключает VPN, прямой доступ возможен.","Pausing turns off VPN. Direct network access is possible.");
        set(note,msg);display(note,!msg.isEmpty());
        String alert="";
        if(live){
            alert=tr("Отключитесь для изменения настроек.","Disconnect to change settings.");
            if(!notificationAccess() || !channelVisible())alert+=" "+tr("Уведомления отключены. Управление в шторке недоступно.",
                    "Notifications are off. Controls in the notification shade are unavailable.");
        }
        set(warnings,alert);display(warnings,!alert.isEmpty());
        boolean edit=editable();
        ui.enable(lang,edit);ui.enable(addServer,edit);
        ui.enable(bootRow,!busy && !awaiting && (startOnBoot || (config!=null && config.readyForBoot())));
        bootRow.show(startOnBoot?tr("После перезагрузки и разблокировки","After restart and unlock"):tr("Выключен","Off"));
        display(preferences,config!=null);display(quickPanel,config!=null);
        display((View)bootRow.getParent(),config!=null && config.advanced && !config.proxy);
        boolean available=now==UP && proxyMode && !proxyPassword.isEmpty();
        display(reveal,available);
        if(!available || SystemClock.elapsedRealtime()>=revealUntil){
            if(revealUntil!=0 || password.getVisibility()!=View.GONE)hidePassword();
        }else{
            set(password,proxyPassword);display(password,true);
        }
        set(reveal,revealUntil==0?tr("Показать пароль","Show password"):tr("Скрыть пароль","Hide password"));
        offerUpdate();
        if(config==null)return;
        for(View control:new View[]{server,manage,refresh,rule,applications,dnsRow,mtuRow,simple,advanced,vpn,proxy,quickModeRow,quickServersRow})ui.enable(control,edit);
        highlight(simple,!config.advanced);highlight(advanced,config.advanced);
        highlight(vpn,!config.proxy);highlight(proxy,config.proxy);
        display(vpnFields,config.advanced);
        display(fragmentRow,config.advanced);
        display(scope,config.proxy || !config.advanced);
        set(scope,config.proxy?
                tr("Системный прокси · "+rules()[config.policy]+". Android применяет это правило к приложениям."+
                        (config.policy==0 || config.advanced?"":" Список меняется в продвинутом режиме.")+
                        "\nHTTP / SOCKS5 · 127.0.0.1:10888 · логин j0vp. Пароль доступен после подключения.",
                   "System proxy · "+rules()[config.policy]+". Android applies this rule to apps."+
                        (config.policy==0 || config.advanced?"":" Edit the app list in Advanced mode.")+
                        "\nHTTP / SOCKS5 · 127.0.0.1:10888 · username j0vp. Password available after connecting."):
                "VPN · "+rules()[config.policy]+(config.policy==0?"":tr(". Список меняется в продвинутом режиме.",". Edit the app list in Advanced mode.")));
        set(rule.label,config.proxy?tr("Через прокси","Route through proxy"):tr("Через VPN","Route through VPN"));
        set(dnsRow.label,config.proxy?tr("DNS через прокси","DNS through proxy"):tr("DNS через VPN","DNS through VPN"));
        String score=has&&!running()?pingLabel(p):"";
        server.show(has?p.name+(score.isEmpty()?"":"   ·   "+score):tr("Добавить сервер","Add server"));
        display(manage,has || hasSub());display(refresh,hasSub());
        rule.show(rules()[config.policy]);
        display(applications,config.policy!=0);
        applications.show(config.apps.isEmpty()?tr("Выбрать приложения","Select apps"):
                tr("Выбрано: ","Selected: ")+config.apps.size());
        dnsRow.show(RESOLVERS[config.dns]);mtuRow.show(Integer.toString(config.mtu));
        quickModeRow.show(quickModes()[config.quickMode]);
        display(quickServersRow,config.quickMode!=QuickConnect.BEST_ALL);
        set(quickServersRow.label,config.quickMode==QuickConnect.SPECIFIC?tr("Сервер плитки","Tile server"):tr("Серверы плитки","Tile servers"));
        if(config.quickMode==QuickConnect.SPECIFIC){
            int index=QuickConnect.specificIndex(config);
            quickServersRow.show(index<0?tr("Выбрать сервер","Select server"):NotificationUi.label(config.profiles.get(index).name,english));
        }else{
            int count=QuickConnect.candidates(config).size();
            quickServersRow.show(count==0?tr("Выбрать серверы","Select servers"):tr("Выбрано: ","Selected: ")+count);
        }
        ui.enable(fragmentRow,edit && has && p.canFragment());
        fragmentRow.show(!has?tr("Сначала выберите сервер","Select a server first"):
                !p.canFragment()?tr("Недоступна для профиля","Unavailable for this profile"):fragments()[config.fragment]);
    }

    private void beginQuickConnect(){
        if(!quickConnect || busy || config==null || !visible || !alive())return;
        quickConnect=false;
        if(running())return;
        List<Integer> candidates=QuickConnect.candidates(config);
        if(candidates.isEmpty()){
            if(config.profiles.isEmpty())importSheet();
            else tell(config.quickMode==QuickConnect.SPECIFIC?
                    tr("Сервер быстрого подключения недоступен. Выберите другой в настройках.","The quick connect server is unavailable. Choose another one in Settings."):
                    tr("Выберите серверы быстрого подключения в настройках.","Choose quick connect servers in Settings."));
            QuickTileService.refresh(this);return;
        }
        if(config.quickMode==QuickConnect.SPECIFIC){selectQuickProfile(candidates.get(0));return;}
        quickProbing=true;busy=true;feedback=tr("Выбор лучшего сервера…","Selecting the fastest server…");update();
        QuickTileService.selecting(this,true);
        final long token=++quickGeneration;
        final java.util.Map<Integer,Integer> measured=new java.util.HashMap<>();
        final int[] remaining={candidates.size()};
        quickJobs=new ArrayList<>();
        for(int index:candidates){
            Profile profile=config.profiles.get(index);
            quickJobs.add(PINGS.submit(()->{
                int ms;
                try{ms=running()?-1:measureLatency.applyAsInt(profile);}catch(RuntimeException unavailable){ms=-1;}
                final int value=ms;
                main.post(()->{
                    if(token!=quickGeneration || !alive() || !quickProbing)return;
                    measured.put(index,value);
                    if(--remaining[0]!=0)return;
                    quickProbing=false;quickJobs=null;busy=false;
                    QuickTileService.selecting(this,false);
                    int best=QuickConnect.best(config,measured);
                    if(best<0){tell(tr("Ни один сервер не ответил. Подключение не начато.","No servers replied. Connection was not started."));return;}
                    selectQuickProfile(best);
                });
            }));
        }
    }
    private void cancelQuickProbe(){
        ++quickGeneration;
        if(quickJobs!=null){for(java.util.concurrent.Future<?> job:quickJobs)job.cancel(true);quickJobs=null;}
        if(quickProbing){
            quickProbing=false;busy=false;feedback="";
            QuickTileService.selecting(this,false);
        }
    }
    private void selectQuickProfile(int index){
        if(!visible || !alive() || running())return;
        feedback="";
        if(config.selected==index){toggle();return;}
        final String link=config.profiles.get(index).link;
        saveEdit(s->{
            int selected=QuickConnect.indexOfLink(s,link);
            if(selected<0)throw new IllegalArgumentException("Quick profile unavailable");
            s.selected=selected;return 0;
        },false,true,()->{
            if(visible && alive() && !running())toggle();
        });
    }

    private boolean approved;
    private void toggle(){
        if(awaiting || busy)return;
        if(running()){send(STOP);return;}
        if(config==null){load();return;}
        if(selected()==null){importSheet();return;}
        if(config.policy!=0 && config.apps.isEmpty()){pickApplications();return;}
        if(Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED && !asked){
            PhoneUi.Sheet sheet=ui.new Sheet(tr("Управление подключением","Connection controls"));
            ui.add(sheet.body,ui.text(tr("Разрешите уведомления, чтобы видеть пинг и управлять подключением из шторки. Без разрешения используйте кнопки в приложении.",
                    "Allow notifications to see latency and control the connection from the notification shade. Without permission, use the app controls."),15,GRAY,false),14);
            sheet.action(tr("Без них","Skip"),false,()->{sheet.close();asked=true;prepare(START);});
            sheet.action(tr("Разрешить","Allow"),true,()->{
                sheet.close();asked=true;pending=START;awaiting=true;update();
                try{requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},REQUEST_NOTIFICATIONS);}
                catch(RuntimeException denied){prepare(START);}
            });
            show(sheet);
        }else prepare(START);
    }
    private void pauseOrResume(){
        if(awaiting || busy)return;
        if(state==UP)send(PAUSE);
        else if(state==PAUSED)prepare(RESUME);
    }
    private void prepare(String command){
        pending=command;awaiting=true;approved=false;
        try{
            Intent permission=VpnService.prepare(this);
            if(permission!=null)startActivityForResult(permission,REQUEST_VPN);
            else {approved=true;sendPending();}
            update();
        }catch(RuntimeException failure){permissionDenied();}
    }
    private void permissionDenied(){
        awaiting=false;pending=null;approved=false;
        tell(config!=null && config.proxy?
                tr("Android не разрешил запуск системного прокси через VPN.","VPN permission for the system proxy was not granted by Android."):
                tr("Android не разрешил запуск VPN.","VPN permission was not granted by Android."));
    }
    private void sendPending(){
        if(busy)return;
        String action=pending;
        approved=false;pending=null;awaiting=false;
        if(selected()==null || (START.equals(action) && running()) || (RESUME.equals(action) && state!=PAUSED))return;
        if(START.equals(action) || RESUME.equals(action))send(action);
    }
    private void send(String action){
        feedback="";previousState=state;awaiting=true;
        waitUntil=SystemClock.elapsedRealtime()+3500;
        VpnController.command(this,action,config!=null && config.proxy);update();
    }
    @Override public void onRequestPermissionsResult(int code,String[] permissions,int[] grants){
        super.onRequestPermissionsResult(code,permissions,grants);
        if(code==REQUEST_NOTIFICATIONS && START.equals(pending))prepare(START);
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(request==REQUEST_VPN && pending!=null){
            if(result!=RESULT_OK)permissionDenied();
            else {approved=true;sendPending();}
        }
    }

    private interface Choice {void select(int value);}
    private void choose(String title,String[] names,int selected,String help,Choice listener){
        if(!editable())return;
        PhoneUi.Sheet sheet=ui.new Sheet(title);
        if(!TextUtils.isEmpty(help))ui.add(sheet.body,ui.text(help,14,GRAY,false),12);
        for(int i=0;i<names.length;i++){
            int n=i;
            Button item=ui.button(names[i]+(n==selected?"   ✓":""),n==selected,()->{
                sheet.close();listener.select(n);
            });
            item.setSelected(n==selected);
            ui.add(sheet.body,item,9);
        }
        sheet.action(cancel(),false,sheet::close);show(sheet);
    }
    private void chooseRule(){
        choose(config.proxy?tr("Через прокси","Route through proxy"):tr("Через VPN","Route through VPN"),rules(),config.policy,
                config.proxy?
                tr("Выберите, какие приложения Android направляет через системный прокси: все, только выбранные или все кроме выбранных. В список входят приложения с иконкой запуска.",
                  "Choose which apps Android routes through the system proxy: all, selected only, or all except selected. The list contains launchable apps."):
                tr("В список входят приложения с иконкой запуска. Если Android блокирует трафик вне VPN, исключённые приложения могут потерять доступ в интернет.",
                  "You can select launchable apps. If Android blocks traffic outside the VPN, excluded apps may lose internet access."),
                value->{
                    if(value==0)saveEdit(s->{s.policy=0;return 0;},false);
                    else openAppList(value);
                });
    }
    private String[] quickModes(){
        return new String[]{tr("Лучший из всех","Fastest of all"),tr("Выбранный сервер","Specific server"),tr("Лучший из выбранных","Fastest of selected")};
    }
    private void chooseQuickMode(){
        choose(tr("Быстрое подключение","Quick connect"),quickModes(),config.quickMode,
                tr("Плитка J0Vpn в быстрых настройках подключает выбранный сервер или измеряет задержку и выбирает лучший. Прямые проверки раскрывают ваш IP серверам.",
                  "The J0Vpn quick-settings tile connects a chosen server or measures latency and picks the fastest. Direct tests reveal your IP to the servers."),
                value->{if(value==QuickConnect.BEST_ALL)saveEdit(s->{s.quickMode=value;return 0;},false,true);else openQuickPicker(value);});
    }
    private void pickQuickTarget(){if(editable())openQuickPicker(config.quickMode);}
    private void openQuickPicker(int mode){
        if(!editable() || mode==QuickConnect.BEST_ALL)return;
        if(config.profiles.isEmpty()){importSheet();return;}
        List<Item> rows=new ArrayList<>();
        Set<String> seen=new HashSet<>();
        int index=0;
        for(Profile profile:config.profiles){
            String id=QuickConnect.id(profile);seen.add(id);
            rows.add(new Item(profile.name,profileInfo(profile)+"  ·  "+profile.port,index++,id));
        }
        if(mode==QuickConnect.BEST_SELECTED)for(String id:config.quickServers)if(!seen.contains(id))
            rows.add(new Item(tr("Недоступно · снимите выбор","Unavailable · deselect"),id,-1,id));
        new Picker(rows,mode==QuickConnect.SPECIFIC?0:1,mode).open();
    }
    private void chooseMtu(){
        int at=0;while(at<MTUS.length && MTUS[at]!=config.mtu)at++;
        choose("MTU",new String[]{"1280","1400","1500"},at,
                tr("Максимальный размер пакета в байтах. Если сайты загружаются не полностью, попробуйте 1280.",
                  "Maximum packet size in bytes. Try 1280 if websites only load partially."),
                n->saveEdit(s->{s.mtu=MTUS[n];return 0;},false));
    }
    private void chooseFragment(){
        if(selected()==null || !selected().canFragment())return;
        choose(tr("Фрагментация TLS","TLS fragmentation"),fragments(),config.fragment,
                tr("Разделить начало TLS-соединения с сервером. При выборе несовместимого профиля опция выключится.",
                  "Split the first TLS message to the server. Choosing an incompatible profile turns this off."),
                n->saveEdit(s->{s.fragment=n;return 0;},false));
    }
    private void chooseStartup(){
        if(config==null || config.proxy)return;
        boolean enable=!startOnBoot;
        confirm(tr("Автозапуск VPN","VPN startup"),
                enable?tr("После перезагрузки и первой разблокировки J0Vpn попробует подключиться к выбранному серверу. До подключения трафик может идти напрямую.",
                    "After a restart and first unlock, J0Vpn will try the selected server once. Traffic may go directly until connected."):
                    tr("После перезагрузки подключайтесь вручную. Текущий сеанс не изменится.",
                    "Connect manually after a restart. Your current session will not change."),
                enable?tr("Включить","Enable"):tr("Выключить","Disable"),()->{
            try{
                if(enable && (config==null || !config.readyForBoot() || VpnService.prepare(this)!=null)){
                    popup(tr("Сначала подключитесь вручную и подтвердите разрешение VPN в Android.",
                             "Connect manually first and grant Android VPN permission."));
                    return;
                }
                BootReceiver.enable(this,enable);
                startOnBoot=BootReceiver.enabled(this);
                update();
            }catch(RuntimeException denied){
                popup(tr("Android не разрешил изменить автозапуск.","Android did not allow changing VPN startup."));
            }
        });
    }
    private void refreshProfiles(){
        if(editable() && hasSub())saveEdit(Settings::refresh,true);
    }
    private void manageProfiles(){
        if(!editable())return;
        PhoneUi.Sheet sheet=ui.new Sheet(tr("Серверы","Servers"));
        Profile p=selected();
        if(p!=null)ui.add(sheet.body,ui.text(p.name,16,GRAY,true),12);
        if(p!=null)ui.add(sheet.body,ui.button(tr("Удалить сервер","Remove server"),false,()->{
            sheet.close();
            confirm(tr("Удалить сервер?","Remove server?"),tr("При обновлении подписки сервер может вернуться.",
                "The server may return after you refresh the subscription."),tr("Удалить","Remove"),
                ()->saveEdit(s->{s.removeSelected();return 0;},false));
        }),12);
        if(hasSub())ui.add(sheet.body,ui.button(tr("Удалить подписку","Remove subscription"),false,()->{
            sheet.close();
            confirm(tr("Удалить подписку?","Remove subscription?"),tr("Ссылка и серверы подписки будут удалены.",
                "The subscription URL and its servers will be removed."),tr("Удалить","Remove"),
                ()->saveEdit(s->{s.removeSubscription();return 0;},false));
        }),9);
        if(config.profiles.size()>1 || hasSub())ui.add(sheet.body,ui.button(tr("Удалить всё","Remove all"),false,()->{
            sheet.close();
            confirm(tr("Удалить всё?","Remove all?"),tr("Все серверы и подписка будут удалены.",
                "This removes all saved servers and the subscription."),tr("Удалить","Remove"),
                ()->saveEdit(s->{s.clear();return 0;},false));
        }),9);
        sheet.action(tr("Закрыть","Close"),true,sheet::close);
        show(sheet);
    }
    private EditText field(String hint,boolean secret){
        EditText edit=new EditText(this);
        edit.setTextSize(15);edit.setTextColor(WHITE);edit.setHintTextColor(GRAY);
        edit.setBackgroundTintList(null);edit.setBackground(ui.rounded(PAPER,10,true));
        edit.setHint(hint);edit.setContentDescription(hint);
        edit.setPadding(ui.dp(12),ui.dp(10),ui.dp(12),ui.dp(10));
        edit.setMinimumHeight(ui.dp(48));edit.setSaveEnabled(false);
        edit.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        if(Build.VERSION.SDK_INT>=29)edit.setImportantForContentCapture(View.IMPORTANT_FOR_CONTENT_CAPTURE_NO_EXCLUDE_DESCENDANTS);
        edit.setImeOptions(EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING|EditorInfo.IME_FLAG_NO_EXTRACT_UI|EditorInfo.IME_ACTION_DONE);
        edit.setFilterTouchesWhenObscured(true);
        if(secret){
            edit.setInputType(InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_PASSWORD|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS|InputType.TYPE_TEXT_FLAG_MULTI_LINE);
            edit.setTransformationMethod(PasswordTransformationMethod.getInstance());
            edit.setMinLines(2);edit.setMaxLines(3);
        }else{
            edit.setSingleLine(true);edit.setFilters(new InputFilter[]{new InputFilter.LengthFilter(120)});
        }
        return edit;
    }
    private void importSheet(){
        if(!editable())return;
        PhoneUi.Sheet sheet=ui.new Sheet(tr("Добавить сервер","Add server"));
        ui.add(sheet.body,ui.text(tr("Вставьте HTTPS-ссылку на подписку или ссылки VLESS, Trojan, Shadowsocks и Hysteria 2 по одной в строке.",
            "Paste an HTTPS subscription URL or VLESS, Trojan, Shadowsocks and Hysteria 2 links, one per line."),14,GRAY,false),12);
        EditText input=ui.add(sheet.body,field(tr("Ссылка","Link"),true),12);
        String tooLong=tr("Слишком длинная ссылка. Используйте адрес подписки.","Input too long. Use a subscription URL.");
        input.setFilters(new InputFilter[]{(source,start,end,dest,lo,hi)->{
            if(dest.length()-(hi-lo)+(end-start)<=65536)return null;
            popup(tooLong);return dest.subSequence(lo,hi);
        }});
        ui.add(sheet.body,ui.button(tr("Вставить","Paste"),false,()->{
            try{
                ClipData data=getSystemService(ClipboardManager.class).getPrimaryClip();
                CharSequence raw=data!=null && data.getItemCount()>0?data.getItemAt(0).getText():null;
                if(TextUtils.isEmpty(raw)){popup(tr("В буфере нет текста.","No text in the clipboard."));return;}
                if(raw.length()>65536){popup(tooLong);return;}
                input.setText(raw.toString());input.setSelection(input.length());
            }catch(RuntimeException unavailable){popup(tr("Буфер обмена недоступен.","Clipboard unavailable."));}
        }),9);
        if(hasSub())ui.add(sheet.body,ui.text(tr("Новая подписка заменит предыдущую.","A new subscription replaces the previous one."),13,GRAY,false),10);
        sheet.action(cancel(),false,()->{input.getText().clear();sheet.close();});
        sheet.action(tr("Добавить","Add"),true,()->{
            String source=input.getText().toString().trim();
            if(source.isEmpty()){input.setError(tr("Вставьте ссылку.","Enter a link."));return;}
            input.getText().clear();sheet.close();
            saveEdit(s->s.importText(source),true);
        });
        sheet.dialog.setOnCancelListener(d->input.getText().clear());
        show(sheet);
    }


    private static final class Item {
        final String label,description,key;
        final int index;
        Item(String name,String info,int id){this(name,info,id,info);}
        Item(String name,String info,int id,String stableKey){label=name;description=info;index=id;key=stableKey;}
    }
    private final class Picker extends BaseAdapter {
        final PhoneUi.Sheet sheet;
        final ArrayList<Item> choices=new ArrayList<>();
        final List<Item> all;
        final Set<String> selectedApps;
        final TextView summary,empty;
        final ListView list;
        final int policy,quick;
        final EditText search;
        Button testAll,sort,pickBest;
        boolean sorted;
        int completed;
        List<java.util.concurrent.Future<?>> jobs;
        Picker(List<Item> items,int ruleIndex){this(items,ruleIndex,0);}
        Picker(List<Item> items,int ruleIndex,int quickMode){
            policy=ruleIndex;quick=quickMode;all=items;
            selectedApps=policy==0?null:new HashSet<>(quick==QuickConnect.BEST_SELECTED?config.quickServers:config.apps);
            sheet=ui.new Sheet(quick==QuickConnect.SPECIFIC?tr("Сервер быстрого подключения","Quick connect server"):
                    quick==QuickConnect.BEST_SELECTED?tr("Серверы быстрого подключения","Quick connect servers"):
                    policy==0?tr("Выбрать сервер","Select server"):rules()[policy]);
            sheet.outer.removeView(sheet.scroller);
            search=field(tr("Поиск","Search"),false);
            LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(MATCH,WRAP);
            lp.topMargin=ui.dp(10);sheet.outer.addView(search,1,lp);
            list=new ListView(MainActivity.this);
            summary=ui.text("",13,GRAY,false);
            summary.setPadding(0,ui.dp(7),0,ui.dp(7));
            summary.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
            if(policy==0){
                LinearLayout bar=ui.box(true);
                ui.flex(bar,summary,0);
                sort=ui.button("",false,()->{sorted=!sorted;filter(search.getText().toString());list.setSelection(0);});
                sort.setTextSize(13);
                bar.addView(sort);
                sheet.outer.addView(bar,2,new LinearLayout.LayoutParams(MATCH,WRAP));
            }else sheet.outer.addView(summary,2,new LinearLayout.LayoutParams(MATCH,WRAP));
            FrameLayout frame=new FrameLayout(MainActivity.this);
            list.setDividerHeight(0);
            frame.addView(list,new FrameLayout.LayoutParams(MATCH,MATCH));
            empty=ui.text(tr("Ничего не найдено","No matches"),14,GRAY,false);
            empty.setGravity(Gravity.CENTER);
            frame.addView(empty,new FrameLayout.LayoutParams(MATCH,MATCH));
            sheet.outer.addView(frame,3,new LinearLayout.LayoutParams(MATCH,ui.dp(356),1));
            list.setEmptyView(empty);
            list.setAdapter(this);
            list.setOnItemClickListener((parent,view,at,id)->pick(choices.get(at)));
            search.addTextChangedListener(new TextWatcher(){
                public void beforeTextChanged(CharSequence s,int a,int b,int c){}
                public void onTextChanged(CharSequence s,int a,int b,int c){}
                public void afterTextChanged(Editable text){filter(text.toString());}
            });
            sheet.action(cancel(),false,sheet::close);
            if(policy==0){
                TextView hint=ui.text(tr("При прямой проверке серверы увидят ваш IP. Для Hysteria 2 используется ICMP, для остальных — TCP.",
                    "Direct tests reveal your IP to the servers. Hysteria 2 uses ICMP, others use TCP."),12,GRAY,false);
                hint.setPadding(0,ui.dp(6),0,0);
                sheet.outer.addView(hint,4,new LinearLayout.LayoutParams(MATCH,WRAP));
                pickBest=ui.button(tr("Выбрать лучший","Pick fastest"),true,()->pingAll(true));
                LinearLayout.LayoutParams bestLayout=new LinearLayout.LayoutParams(MATCH,WRAP);
                bestLayout.topMargin=ui.dp(10);
                sheet.outer.addView(pickBest,5,bestLayout);
                testAll=ui.button("",false,()->pingAll(false));
                ui.flex(sheet.footer,testAll,8);
            }
            if(policy!=0)sheet.action(save(),true,()->{
                for(Item row:all)if(row.index<0 && selectedApps.contains(row.key)){
                    popup(quick==QuickConnect.BEST_SELECTED?tr("Снимите выбор недоступных серверов.","Deselect unavailable servers first."):
                            tr("Снимите выбор недоступных приложений.","Deselect unavailable apps first."));return;
                }
                if(selectedApps.isEmpty()){
                    popup(quick==QuickConnect.BEST_SELECTED?tr("Выберите хотя бы один сервер.","Select at least one server."):
                            tr("Выберите хотя бы одно приложение.","Select at least one app."));return;
                }
                Set<String> packages=new HashSet<>(selectedApps);
                sheet.close();
                if(quick==QuickConnect.BEST_SELECTED)saveEdit(s->{s.quickMode=quick;s.quickServers.clear();s.quickServers.addAll(packages);return 0;},false,true);
                else saveEdit(s->{s.policy=policy;s.apps.clear();s.apps.addAll(packages);return 0;},false);
            });
            filter("");
        }
        void open(){
            show(sheet);
            if(policy==0){
                list.setSelection(quick==QuickConnect.SPECIFIC?Math.max(0,QuickConnect.specificIndex(config)):config.selected);
                sheet.dialog.setOnDismissListener(d->{
                    if(current==d)current=null;
                    stopTests();
                });
            }
        }
        void stopTests(){
            if(jobs==null)return;
            for(java.util.concurrent.Future<?> job:jobs)job.cancel(true);
            jobs=null;
        }
        void pingAll(boolean autoPick){
            if(jobs!=null){stopTests();count();notifyDataSetChanged();return;}
            if(!editable())return;
            List<java.util.concurrent.Future<?>> batch=new ArrayList<>();
            jobs=batch;latencies.clear();completed=0;sorted=false;
            filter(search.getText().toString());
            java.util.Map<String,List<Profile>> groups=new java.util.LinkedHashMap<>();
            for(Profile profile:config.profiles)
                groups.computeIfAbsent(target(profile),key->new ArrayList<>()).add(profile);
            for(List<Profile> group:groups.values()){
                Profile profile=group.get(0);
                batch.add(PINGS.submit(()->{
                    if(Thread.currentThread().isInterrupted())return;
                    int ms=running()?-1:measureLatency.applyAsInt(profile);
                    main.post(()->{
                        if(jobs!=batch||!alive()||!sheet.dialog.isShowing())return;
                        if(!editable()){stopTests();sheet.close();return;}
                        latencies.put(target(profile),ms);
                        completed+=group.size();
                        if(completed==all.size()){
                            jobs=null;
                            if(autoPick){
                                int selected=quick==QuickConnect.SPECIFIC?QuickConnect.specificIndex(config):config.selected;
                                Item best=all.get(selected>=0?selected:config.selected);
                                for(Item row:all)if(order(row)<order(best))best=row;
                                if(order(best)!=Integer.MAX_VALUE){pick(best);return;}
                                popup(tr("Ни один сервер не ответил. Выбор сохранён.","No servers replied. Your selection is unchanged."));
                            }
                        }
                        count();notifyDataSetChanged();
                    });
                }));
            }
        }
        int order(Item row){
            Integer value=latencies.get(target(config.profiles.get(row.index)));
            return value==null||value<0?Integer.MAX_VALUE:value;
        }
        void filter(String query){
            query=query.trim().toLowerCase(Locale.ROOT);
            choices.clear();
            for(Item row:all)if(query.isEmpty() || row.label.toLowerCase(Locale.ROOT).contains(query)
                    || row.description.toLowerCase(Locale.ROOT).contains(query))choices.add(row);
            if(sorted)choices.sort(java.util.Comparator.comparingInt(this::order));
            count();notifyDataSetChanged();
        }
        void count(){
            if(policy!=0){
                summary.setText(tr("Выбрано: ","Selected: ")+selectedApps.size()+(quick==QuickConnect.BEST_SELECTED?"":" / 100"));return;
            }
            summary.setText(jobs==null?tr("Серверов · ","Servers · ")+choices.size():tr("Проверено ","Checked ")+completed+" / "+all.size());
            ui.enable(pickBest,jobs==null);
            testAll.setText(jobs==null?tr("Пинг всех","Ping all"):tr("Остановить","Stop"));
            sort.setText(sorted?tr("По порядку","Original order"):tr("По пингу ↑","By ping ↑"));
            sort.setVisibility(jobs==null&&!latencies.isEmpty()?View.VISIBLE:View.GONE);
        }
        void pick(Item row){
            if(policy==0){
                stopTests();sheet.close();
                if(quick==QuickConnect.SPECIFIC)saveEdit(s->{s.quickMode=quick;s.quickServer=row.key;return 0;},false,true);
                else saveEdit(s->{s.selected=row.index;return 0;},false);
            }else{
                if(!selectedApps.remove(row.key)){
                    if(row.index<0)return;
                    int limit=quick==QuickConnect.BEST_SELECTED?500:100;
                    if(selectedApps.size()>=limit){popup(quick==QuickConnect.BEST_SELECTED?tr("Можно выбрать до 500 серверов.","Choose up to 500 servers."):
                            tr("Можно выбрать до 100 приложений.","Choose up to 100 apps."));return;}
                    selectedApps.add(row.key);
                }
                count();notifyDataSetChanged();
            }
        }
        @Override public int getCount(){return choices.size();}
        @Override public Item getItem(int position){return choices.get(position);}
        @Override public long getItemId(int position){return position;}
        @Override public View getView(int position,View reusable,ViewGroup parent){
            Item item=getItem(position);
            LinearLayout row;
            if(reusable==null){
                row=ui.box(true);
                row.setPadding(0,ui.dp(9),0,ui.dp(9));
                row.setMinimumHeight(ui.dp(60));
                LinearLayout words=ui.box(false);
                TextView name=ui.add(words,ui.text("",16,WHITE,true),0);
                name.setEllipsize(TextUtils.TruncateAt.END);name.setMaxLines(2);
                TextView info=ui.add(words,ui.text("",12,GRAY,false),4);
                info.setEllipsize(TextUtils.TruncateAt.MIDDLE);info.setSingleLine(true);
                ui.flex(row,words,0);
                CheckBox mark=new CheckBox(MainActivity.this);
                mark.setClickable(false);mark.setFocusable(false);
                mark.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
                mark.setButtonTintList(android.content.res.ColorStateList.valueOf(WHITE));
                row.addView(mark);
                row.setTag(new Object[]{name,info,mark});
            }else row=(LinearLayout)reusable;
            Object[] controls=(Object[])row.getTag();
            ((TextView)controls[0]).setText(item.label);
            String info=item.description;
            if(policy==0){
                String score=pingLabel(config.profiles.get(item.index));
                if(!score.isEmpty())info=score+"   ·   "+info;
                else if(jobs!=null)info="…   ·   "+info;
            }
            ((TextView)controls[1]).setText(info);
            boolean checked=policy==0?item.index==(quick==QuickConnect.SPECIFIC?QuickConnect.specificIndex(config):config.selected):selectedApps.contains(item.key);
            ((CheckBox)controls[2]).setChecked(checked);
            row.setContentDescription(item.label+", "+info+", "+
                    (checked?tr("Выбрано","Selected"):tr("Не выбрано","Not selected")));
            return row;
        }
    }

    private void pickServer(){
        if(!editable())return;
        if(config.profiles.isEmpty()){importSheet();return;}
        List<Item> rows=new ArrayList<>();
        int index=0;
        for(Profile profile:config.profiles)rows.add(new Item(profile.name,profileInfo(profile)+"  ·  "+profile.port,index++));
        new Picker(rows,0).open();
    }
    private void pickApplications(){if(editable() && config.policy!=0)openAppList(config.policy);}
    private void openAppList(int policy){
        if(!editable())return;
        Context c=getApplicationContext();
        Set<String> savedApps=new HashSet<>(config.apps);
        busy=true;tell(tr("Загрузка приложений…","Loading apps…"));
        IO.execute(()->{
            try{
                PackageManager pm=c.getPackageManager();
                Intent launcher=new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
                List<Item> rows=new ArrayList<>();
                Set<String> seen=new HashSet<>();
                for(ResolveInfo info:pm.queryIntentActivities(launcher,0)){
                    if(info.activityInfo==null || !info.activityInfo.enabled || !info.activityInfo.exported)continue;
                    String pkg=info.activityInfo.packageName;
                    if(c.getPackageName().equals(pkg) || !seen.add(pkg))continue;
                    String label=pkg;
                    try{
                        CharSequence title=info.loadLabel(pm);
                        if(title!=null && title.length()<=250)label=title.toString().replaceAll("[\\p{Cc}\\p{Cf}\\p{Zl}\\p{Zp}]","").trim();
                    }catch(RuntimeException ignored){}
                    rows.add(new Item(label.isEmpty()?pkg:label,pkg,0));
                }
                for(String pkg:savedApps)if(!seen.contains(pkg))
                    rows.add(new Item(tr("Недоступно · снимите выбор","Unavailable · deselect"),pkg,-1));
                Collator collator=Collator.getInstance();
                Collections.sort(rows,(a,b)->{
                    int bySelected=Boolean.compare(savedApps.contains(b.description),savedApps.contains(a.description));
                    return bySelected==0?collator.compare(a.label,b.label):bySelected;
                });
                main.post(()->{
                    if(!alive())return;
                    busy=false;tell("");
                    if(rows.isEmpty())tell(tr("Приложения с иконками запуска не найдены.","No launchable apps found."));
                    else if(editable())new Picker(rows,policy).open();
                });
            }catch(RuntimeException failed){
                main.post(()->{
                    if(alive()){busy=false;tell(tr("Не удалось загрузить список приложений.","Unable to load installed apps."));}
                });
            }
        });
    }
}

