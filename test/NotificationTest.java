package app.j0vpn;
import android.app.*;
import android.content.*;
import android.Manifest;
import android.os.*;
import android.widget.*;
import java.util.concurrent.TimeUnit;
import java.lang.reflect.Field;
import org.junit.*;
import org.junit.runner.RunWith;
import org.robolectric.*;
import org.robolectric.android.controller.ActivityController;
import org.robolectric.annotation.*;
import static org.junit.Assert.*;
import static org.robolectric.Shadows.shadowOf;
import static app.j0vpn.VpnController.*;

@RunWith(RobolectricTestRunner.class)
@Config(sdk=35,shadows={NotificationTest.MemoryVault.class,NotificationTest.ShadowTile.class,NotificationTest.ShadowTileService.class},instrumentedPackages={"app.j0vpn"},packageName="app.j0vpn",qualifiers="en-rUS-w390dp-h844dp-port-xhdpi")
@LooperMode(LooperMode.Mode.PAUSED)

public class NotificationTest {
    // AndroidKeyStore is a device service, unavailable on a desktop JVM.
    @Implements(value=ProfileVault.class,isInAndroidSdk=false)
    public static class MemoryVault {
        static volatile byte[] contents;
        @Implementation public static byte[] read(Context c) { return contents==null ? null : contents.clone(); }
        @Implementation public static void write(Context c, byte[] bytes) { contents=bytes.clone(); }
    }
    @Implements(android.service.quicksettings.Tile.class)
    public static class ShadowTile {
        @Implementation public void updateTile(){}
    }
    @Implements(android.service.quicksettings.TileService.class)
    public static class ShadowTileService extends org.robolectric.shadows.ShadowService {
        static Intent collapsed;
        private final android.service.quicksettings.Tile tile=new android.service.quicksettings.Tile();
        @Implementation public android.service.quicksettings.Tile getQsTile(){return tile;}
        @Implementation public void startActivityAndCollapse(Intent intent){collapsed=intent;}
        @Implementation public void onStartListening(){}
        @Implementation public void onStopListening(){}
        @Implementation public void onClick(){}
        @Implementation public static void requestListeningState(Context context,ComponentName component){}
    }
    Application app;
    @Before public void before() {
        app=RuntimeEnvironment.getApplication();
        proxyMode=false;proxyPassword="";
        state=OFF; ping=-1; pingNotice=PingNotice.NONE; currentName=""; message="";rxSpeed=txSpeed=0;
        MainActivity.updateFetcher=current->null;
        MainActivity.pendingUpdate=null;MainActivity.updateRequested=false;MainActivity.updateOffered="";
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(null);
        QuickTileService.selecting(app,false);ShadowTileService.collapsed=null;
        MemoryVault.contents=null;
    }
    private static String body(Notification n){return n.extras.getCharSequence(Notification.EXTRA_TEXT).toString();}
    private static String title(Notification n){return n.extras.getCharSequence(Notification.EXTRA_TITLE).toString();}
    private void action(Notification n,int index,String label,String expected) throws Exception {
        Notification.Action a=n.actions[index];
        assertEquals(label,a.title.toString());
        assertTrue(a.isAuthenticationRequired());
        PendingIntent pi=a.actionIntent;
        assertTrue(shadowOf(pi).isService());
        assertTrue(shadowOf(pi).isImmutable());
        Intent command=shadowOf(pi).getSavedIntent();
        assertNull(command.getExtras());assertNull(command.getData());
        assertEquals(new ComponentName(app,VpnController.class),command.getComponent());
        assertEquals(expected,command.getAction());
        pi.send(); // Robolectric records this intent. The VPN service is never started.
        assertEquals(expected,shadowOf(app).getNextStartedService().getAction());
    }
    @Test public void activeNotificationAndActions() throws Exception {
        NotificationUi.channel(app,true);
        state=UP;ping=37;currentName=NotificationUi.label("Local test",true);
        Notification n=NotificationUi.build(app,true,false,-1);
        assertEquals("J0Vpn · Local test",title(n));
        assertEquals("VPN active · TCP 37 ms",body(n));
        assertEquals(Notification.VISIBILITY_SECRET,n.visibility);
        assertTrue(n.shouldShowForegroundImmediately());
        assertEquals(Notification.CATEGORY_SERVICE,n.category);
        assertTrue((n.flags&Notification.FLAG_ONGOING_EVENT)!=0);
        assertTrue((n.flags&Notification.FLAG_ONLY_ALERT_ONCE)!=0);
        assertTrue((n.flags&Notification.FLAG_LOCAL_ONLY)!=0);
        assertTrue(shadowOf(n.contentIntent).isImmutable());
        assertEquals(new ComponentName(app,MainActivity.class),shadowOf(n.contentIntent).getSavedIntent().getComponent());
        assertEquals(3,n.actions.length);
        action(n,0,"Pause",PAUSE);action(n,1,"Ping",PING);action(n,2,"Disconnect",STOP);
        ping=52;
        Notification ru=NotificationUi.build(app,false,true,-1);
        assertEquals("VPN включён · ICMP 52 мс",body(ru));
        action(ru,0,"Пауза",PAUSE);action(ru,1,"Пинг",PING);action(ru,2,"Отключить",STOP);
        ping=-1;assertEquals("VPN active · TCP —",body(NotificationUi.build(app,true,false,-1)));
    }
    @Test public void notificationPingMeasuresOnceAndRestoresSummary() throws Exception {
        org.robolectric.android.controller.ServiceController<VpnController> controller=pingController();
        try{
            VpnController service=controller.get();
            java.util.concurrent.CountDownLatch entered=new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.CountDownLatch release=new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.atomic.AtomicInteger calls=new java.util.concurrent.atomic.AtomicInteger();
            service.activeLatency=current->{
                calls.incrementAndGet();entered.countDown();
                try{if(!release.await(5,TimeUnit.SECONDS))return -1;}
                catch(InterruptedException interrupted){Thread.currentThread().interrupt();return -1;}
                return 43;
            };
            service.onStartCommand(pingIntent(app),0,1);
            assertTrue(entered.await(5,TimeUnit.SECONDS));waitNotice(PingNotice.MEASURING);
            assertEquals("Measuring ping…",body(posted()));
            service.onStartCommand(pingIntent(app),0,2);
            assertEquals(1,calls.get());
            release.countDown();waitNotice(PingNotice.RESULT);
            assertEquals(43,ping);assertEquals("Ping · TCP 43 ms",body(posted()));
            assertEquals(1200,rxSpeed);assertEquals(3400,txSpeed);
            shadowOf(Looper.getMainLooper()).idleFor(PingNotice.DISPLAY_MS,TimeUnit.MILLISECONDS);
            assertEquals(PingNotice.NONE,pingNotice);
            assertEquals("VPN active · TCP 43 ms",body(posted()));
            assertEquals(1200,rxSpeed);assertEquals(3400,txSpeed);
            assertNull(shadowOf(app).getNextStartedActivity());
        }finally{controller.destroy();}
    }
    @Test public void notificationPingFailureAndMissingServer() throws Exception {
        org.robolectric.android.controller.ServiceController<VpnController> controller=pingController();
        try{
            VpnController service=controller.get();
            java.util.concurrent.atomic.AtomicInteger calls=new java.util.concurrent.atomic.AtomicInteger();
            service.activeLatency=current->{calls.incrementAndGet();return -1;};
            service.onStartCommand(pingIntent(app),0,1);waitNotice(PingNotice.ERROR);
            assertEquals("Ping failed · timeout or server unavailable",body(posted()));
            assertEquals(9,ping);assertEquals(1,calls.get());
            shadowOf(Looper.getMainLooper()).idleFor(PingNotice.DISPLAY_MS,TimeUnit.MILLISECONDS);
            assertEquals("VPN active · TCP 9 ms",body(posted()));
            currentName="";service.onStartCommand(pingIntent(app),0,2);waitNotice(PingNotice.NO_SERVER);
            assertEquals("Ping unavailable · no current server",body(posted()));
            assertEquals(1,calls.get());
            assertNull(shadowOf(app).getNextStartedActivity());
        }finally{controller.destroy();}
    }
    @Test public void notificationPingDropsResultAfterStop() throws Exception {
        org.robolectric.android.controller.ServiceController<VpnController> controller=pingController();
        try{
            VpnController service=controller.get();
            java.util.concurrent.CountDownLatch entered=new java.util.concurrent.CountDownLatch(1);
            java.util.concurrent.CountDownLatch release=new java.util.concurrent.CountDownLatch(1);
            service.activeLatency=current->{
                entered.countDown();
                try{if(!release.await(5,TimeUnit.SECONDS))return -1;}
                catch(InterruptedException interrupted){Thread.currentThread().interrupt();return -1;}
                return 99;
            };
            service.onStartCommand(pingIntent(app),0,1);
            assertTrue(entered.await(5,TimeUnit.SECONDS));
            service.onStartCommand(new Intent(app,VpnController.class).setAction(STOP),0,2);
            assertEquals(PingNotice.NONE,pingNotice);
            release.countDown();
            for(int i=0;i<200&&state!=OFF;i++){
                shadowOf(Looper.getMainLooper()).idle();Thread.sleep(5);
            }
            shadowOf(Looper.getMainLooper()).idle();
            assertEquals(OFF,state);assertEquals(-1,ping);assertEquals(PingNotice.NONE,pingNotice);
            assertEquals("",currentName);assertNull(shadowOf(app).getNextStartedActivity());
        }finally{controller.destroy();}
    }
    @Test public void transitionsAndResume() throws Exception {
        state=CONNECTING;
        Notification n=NotificationUi.build(app,true,false,-1);
        assertEquals("Connecting…",body(n)); assertEquals(1,n.actions.length);action(n,0,"Disconnect",STOP);
        state=UP;
        n=NotificationUi.build(app,false,false,PAUSED);
        assertEquals("Приостановка…",body(n));assertEquals(1,n.actions.length);action(n,0,"Отключить",STOP);
        state=PAUSED;ping=987;
        n=NotificationUi.build(app,false,false,-1);
        assertEquals("Пауза · VPN выключен",body(n));assertEquals(2,n.actions.length);
        action(n,0,"Продолжить",RESUME);action(n,1,"Отключить",STOP);
        n=NotificationUi.build(app,true,false,-1);action(n,0,"Resume",RESUME);
        n=NotificationUi.build(app,true,false,OFF);assertEquals("Disconnecting…",body(n));
        assertTrue(n.actions==null || n.actions.length==0);
    }
    @Test public void privacyAndUnicode(){
        for(String bad:new String[]{"vless://synthetic","host?token=synthetic","demo@example","12121212-1212-4212-8212-121212121212","",null}){
            currentName=NotificationUi.label(bad,true);
            assertEquals("VPN server",currentName);
            assertEquals("J0Vpn · VPN server",title(NotificationUi.build(app,true,false,-1)));
            assertEquals("Сервер VPN",NotificationUi.label(bad,false));
        }
        assertEquals("Москва",NotificationUi.label("Мос\u202eква\r\n",false));
        String text=new String(new char[60]).replace("\0","🌐");
        String shortName=NotificationUi.label(text,false);
        assertTrue(shortName.endsWith("…"));assertEquals(52,shortName.codePointCount(0,shortName.length()));
    }
    @Test public void notificationChannelAndPermission(){
        shadowOf(app).denyPermissions(Manifest.permission.POST_NOTIFICATIONS);
        NotificationUi.channel(app,false);
        NotificationManager manager=app.getSystemService(NotificationManager.class);
        NotificationChannel c=manager.getNotificationChannel("j0vpn.session");
        assertEquals("Подключение VPN",c.getName().toString());
        assertEquals(NotificationManager.IMPORTANCE_LOW,c.getImportance());
        assertEquals(Notification.VISIBILITY_SECRET,c.getLockscreenVisibility());
        assertNull(c.getSound());assertFalse(c.shouldVibrate());assertFalse(c.canShowBadge());
        assertFalse(NotificationUi.visible(app));
        shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);
        assertTrue(NotificationUi.visible(app));
        NotificationUi.channel(app,true);
        assertEquals("VPN session",manager.getNotificationChannel("j0vpn.session").getName().toString());
    }
    private static void snapshot(MainActivity a,String kind) throws Exception {
        if(!"NATIVE".equals(System.getProperty("demo.mode")))return;
        android.view.View v=(android.view.View)field(a,"scroll");
        shadowOf(Looper.getMainLooper()).idleFor(80,TimeUnit.MILLISECONDS);
        int width=390*2,height=844*2;
        v.measure(android.view.View.MeasureSpec.makeMeasureSpec(width,android.view.View.MeasureSpec.EXACTLY),
                  android.view.View.MeasureSpec.makeMeasureSpec(height,android.view.View.MeasureSpec.EXACTLY));
        v.layout(0,0,width,height);
        int full=((ScrollView)v).getChildAt(0).getHeight();
        if(full>height){
            height=full;
            v.measure(android.view.View.MeasureSpec.makeMeasureSpec(width,android.view.View.MeasureSpec.EXACTLY),
                      android.view.View.MeasureSpec.makeMeasureSpec(height,android.view.View.MeasureSpec.EXACTLY));
            v.layout(0,0,width,height);
        }
        android.graphics.Bitmap image=android.graphics.Bitmap.createBitmap(width,height,android.graphics.Bitmap.Config.ARGB_8888);
        image.eraseColor(PhoneUi.PAPER);
        v.draw(new android.graphics.Canvas(image));
        try(java.io.OutputStream dest=new java.io.FileOutputStream("J0Vpn-"+kind+".png")){
            assertTrue(image.compress(android.graphics.Bitmap.CompressFormat.PNG,100,dest));
        }
    }
    private static Object field(MainActivity a,String name) throws Exception {
        Field f=MainActivity.class.getDeclaredField(name);f.setAccessible(true);return f.get(a);
    }
    private static void setField(Object target,String name,Object value) throws Exception {
        Field f=VpnController.class.getDeclaredField(name);f.setAccessible(true);f.set(target,value);
    }
    private Notification posted(){
        NotificationManager manager=app.getSystemService(NotificationManager.class);
        return shadowOf(manager).getNotification(NotificationUi.ID);
    }
    private void waitNotice(int expected) throws Exception {
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            if(pingNotice==expected && posted()!=null)return;
            Thread.sleep(5);
        }
        assertEquals(expected,pingNotice);assertNotNull(posted());
    }
    private org.robolectric.android.controller.ServiceController<VpnController> pingController() throws Exception {
        shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);
        proxyMode=false;NotificationUi.channel(app,true);
        org.robolectric.android.controller.ServiceController<VpnController> controller=
                Robolectric.buildService(VpnController.class).create();
        VpnController service=controller.get();
        state=UP;ping=9;pingNotice=PingNotice.NONE;currentName="One";rxSpeed=1200;txSpeed=3400;
        setField(service,"foreground",true);
        setField(service,"engine",new CoreEngine());
        return controller;
    }
    private static Intent pingIntent(Application app){
        return new Intent(app,VpnController.class).setAction(PING);
    }
    private static void waitEditing(MainActivity a) throws Exception {
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            if(Boolean.FALSE.equals(field(a,"busy")) && field(a,"config")!=null)return;
            Thread.sleep(10);
        }
        fail("No editable activity");
    }
    private static void assertQuietStable(MainActivity a,Object[] identity) throws Exception {
        String[] names={"scroll","board","preferences","vpnFields","rule","scope"};
        for(int i=0;i<names.length;i++)assertSame(names[i],identity[i],field(a,names[i]));
        TextView note=(TextView)field(a,"note");
        assertFalse(note.isShown());
        assertFalse(note.getText().toString().contains("Saving"));
        assertFalse(note.getText().toString().contains("Сохранение"));
        for(String name:new String[]{"simple","advanced","vpn","proxy"}){
            Button control=(Button)field(a,name);
            assertTrue(control.isEnabled());assertEquals(1f,control.getAlpha(),0f);
        }
    }
    private static EditText findInput(android.view.View view){
        if(view instanceof EditText)return (EditText)view;
        if(view instanceof android.view.ViewGroup){
            android.view.ViewGroup group=(android.view.ViewGroup)view;
            for(int i=0;i<group.getChildCount();i++){
                EditText child=findInput(group.getChildAt(i));
                if(child!=null)return child;
            }
        }
        return null;
    }
    @Test public void emptyProfileAndSecureImport() throws Exception {
        Settings s=new Settings();s.english=false;s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            waitEditing(a);
            assertTrue((a.getWindow().getAttributes().flags&android.view.WindowManager.LayoutParams.FLAG_SECURE)!=0);
            Button button=(Button)field(a,"connect");
            assertEquals("Добавить сервер",button.getText().toString());
            snapshot(a,"first-run");
            assertTrue(button.performClick());
            shadowOf(Looper.getMainLooper()).idle();
            Dialog dialog=(Dialog)field(a,"current");
            assertTrue(dialog.isShowing());
            assertTrue((dialog.getWindow().getAttributes().flags&android.view.WindowManager.LayoutParams.FLAG_SECURE)!=0);
            EditText input=findInput(dialog.getWindow().getDecorView());
            assertNotNull(input);
            assertFalse(input.isSaveEnabled());
            assertTrue(input.getTransformationMethod() instanceof android.text.method.PasswordTransformationMethod);
            dialog.dismiss();
        }
    }
    @Test public void activityChangesLanguageAndRendersPing() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");
        s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            waitEditing(a);
            snapshot(a,"en");
            Button lang=(Button)field(a,"lang");
            assertEquals("RU",lang.getText().toString());
            assertTrue(lang.performClick());waitEditing(a);
            assertEquals("EN",((Button)field(a,"lang")).getText().toString());
            assertFalse(Settings.load(app).english);
            snapshot(a,"ru");
            shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);NotificationUi.channel(app,false);
            state=UP;ping=42;currentName="Local";since=SystemClock.elapsedRealtime();rxSpeed=1234;txSpeed=5678;
            shadowOf(Looper.getMainLooper()).idleFor(1100,TimeUnit.MILLISECONDS);
            assertTrue(((TextView)field(a,"timer")).getText().toString().contains("42 мс"));
            String speed=((TextView)field(a,"transfer")).getText().toString();
            assertTrue(speed.contains("1,2 КБ/с") && speed.contains("5,7 КБ/с"));
            assertEquals("Пауза",((Button)field(a,"pause")).getText().toString());
            snapshot(a,"active");
            state=PAUSED;
            shadowOf(Looper.getMainLooper()).idleFor(1100,TimeUnit.MILLISECONDS);
            assertEquals("Продолжить",((Button)field(a,"pause")).getText().toString());
            assertEquals(android.view.View.GONE,((TextView)field(a,"transfer")).getVisibility());
        }
    }
    private static void press(MainActivity activity,String name,String text) throws Exception {
        android.view.View item=(android.view.View)field(activity,name);
        assertTrue(item.isEnabled()&&item.performClick());
        shadowOf(Looper.getMainLooper()).idle();
        Dialog dialog=(Dialog)field(activity,"current");
        java.util.ArrayList<android.view.View> result=new java.util.ArrayList<>();
        dialog.getWindow().getDecorView().findViewsWithText(result,text,android.view.View.FIND_VIEWS_WITH_TEXT);
        for(android.view.View view:result)if(view instanceof Button && ((Button)view).getText().toString().equals(text)){
            assertTrue(view.performClick());shadowOf(Looper.getMainLooper()).idle();return;
        }
        fail(text);
    }
    private static ListView listIn(android.view.View view){
        if(view instanceof ListView)return (ListView)view;
        if(view instanceof android.view.ViewGroup){
            android.view.ViewGroup parent=(android.view.ViewGroup)view;
            for(int i=0;i<parent.getChildCount();i++){
                ListView found=listIn(parent.getChildAt(i));
                if(found!=null)return found;
            }
        }
        return null;
    }
    private static Button action(Dialog d,String text){
        java.util.ArrayList<android.view.View> result=new java.util.ArrayList<>();
        d.getWindow().getDecorView().findViewsWithText(result,text,android.view.View.FIND_VIEWS_WITH_TEXT);
        for(android.view.View v:result)if(v instanceof Button&&((Button)v).getText().toString().equals(text))return (Button)v;
        return null;
    }
    @Test public void pingAndSelect() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@one.example.org:443#First\ntrojan://synthetic@two.example.org:443#Second\ntrojan://synthetic@three.example.org:443#Third");
        s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            waitEditing(a);
            java.util.concurrent.atomic.AtomicInteger hits=new java.util.concurrent.atomic.AtomicInteger();
            a.measureLatency=p->{hits.incrementAndGet();return p.name.equals("First")?-1:p.name.equals("Second")?12:65;};
            press(a,"server","Ping all");
            Dialog dialog=(Dialog)field(a,"current");
            for(int i=0;i<150&&action(dialog,"Ping all")==null;i++){
                Thread.sleep(10);shadowOf(Looper.getMainLooper()).idle();
            }
            assertEquals(3,hits.get());
            assertTrue(action(dialog,"By ping ↑").performClick());
            ListView list=listIn(dialog.getWindow().getDecorView());
            assertNotNull(list);
            assertEquals(3,list.getCount());
            android.view.View first=list.getAdapter().getView(0,null,list);
            assertTrue(first.getContentDescription().toString().contains("Second"));
            assertTrue(first.getContentDescription().toString().contains("12 ms"));
            assertTrue(list.getAdapter().getView(2,null,list).getContentDescription().toString().contains("No reply"));
            findInput(dialog.getWindow().getDecorView()).setText("Second");
            assertEquals(1,list.getCount());
            list.performItemClick(first,0,0);
            waitEditing(a);
            assertEquals(1,Settings.load(app).selected);
            assertNull(shadowOf(app).getNextStartedService());
            a.measureLatency=p->{try{Thread.sleep(1500);}catch(InterruptedException ignored){}return 999;};
            press(a,"server","Ping all");
            dialog=(Dialog)field(a,"current");
            assertTrue(action(dialog,"Stop").performClick());
            shadowOf(Looper.getMainLooper()).idle();
            assertNotNull(action(dialog,"Ping all"));
            assertTrue(((java.util.Map<?,?>)field(a,"latencies")).isEmpty());
            dialog.dismiss();
        }
    }
    private void waitAutoPick(MainActivity activity) throws Exception {
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            if(field(activity,"current")==null){
                waitEditing(activity);
                return;
            }
            Thread.sleep(10);
        }
        fail("Auto-pick did not return to the main screen");
    }
    @Test public void pickFastestServer() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@one.example.org:443#First\ntrojan://synthetic@two.example.org:443#Second\ntrojan://synthetic@three.example.org:443#Third");
        s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            waitEditing(a);
            java.util.concurrent.atomic.AtomicInteger hits=new java.util.concurrent.atomic.AtomicInteger();
            a.measureLatency=p->{hits.incrementAndGet();return p.name.equals("First")?-1:p.name.equals("Second")?12:65;};
            press(a,"server","Pick fastest");waitAutoPick(a);
            assertEquals(3,hits.get());
            assertEquals(1,Settings.load(app).selected);
            a.measureLatency=p->20;
            press(a,"server","Pick fastest");waitAutoPick(a);
            assertEquals(1,Settings.load(app).selected);
            a.measureLatency=p->-1;
            press(a,"server","Pick fastest");
            Dialog dialog=(Dialog)field(a,"current");
            for(int i=0;i<150&&!action(dialog,"Pick fastest").isEnabled();i++){
                Thread.sleep(10);shadowOf(Looper.getMainLooper()).idle();
            }
            assertTrue(action(dialog,"Pick fastest").isEnabled());
            assertTrue(dialog.isShowing());
            assertEquals(1,Settings.load(app).selected);
            a.measureLatency=p->{try{Thread.sleep(1500);}catch(InterruptedException ignored){}return p.name.equals("First")?1:45;};
            assertTrue(action(dialog,"Pick fastest").performClick());
            assertTrue(action(dialog,"Stop").performClick());
            shadowOf(Looper.getMainLooper()).idle();
            assertEquals(1,Settings.load(app).selected);
            assertTrue(dialog.isShowing());
            assertNull(shadowOf(app).getNextStartedService());
            dialog.dismiss();
        }
    }
    @Test public void updateOfferOpensHttpsReleaseOnce() throws Exception {
        // Raw-resource Robolectric setup does not populate manifest versionName.
        shadowOf(app.getPackageManager()).getInternalMutablePackageInfo(app.getPackageName()).versionName="0.0.0";
        Settings s=new Settings();s.english=true;s.save(app);
        java.util.concurrent.atomic.AtomicInteger checks=new java.util.concurrent.atomic.AtomicInteger();
        MainActivity.updateFetcher=current->{
            assertEquals(0,UpdateChecker.compare(current,current));checks.incrementAndGet();
            return new UpdateChecker.Release("9.8.7","android-v9.8.7");
        };
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            for(int i=0;i<200 && field(a,"current")==null;i++){
                shadowOf(Looper.getMainLooper()).idle();Thread.sleep(10);
            }
            Dialog dialog=(Dialog)field(a,"current");
            assertNotNull("version="+app.getPackageManager().getPackageInfo(app.getPackageName(),0).versionName+", checks="+checks.get()+", pending="+MainActivity.pendingUpdate+", busy="+field(a,"busy")+", visible="+field(a,"visible"),dialog);
            assertTrue(dialog.isShowing());
            Button update=action(dialog,"Update");assertNotNull(update);
            assertTrue(update.performClick());shadowOf(Looper.getMainLooper()).idle();
            Intent opened=shadowOf(a).getNextStartedActivity();
            assertNotNull(opened);assertEquals(Intent.ACTION_VIEW,opened.getAction());
            assertEquals("https",opened.getData().getScheme());
            assertEquals("https://github.com/J0shGG/J0Vpn/releases/tag/android-v9.8.7",opened.getDataString());
            assertNull(shadowOf(app).getNextStartedService());
            assertEquals(1,checks.get());
        }
        try(ActivityController<MainActivity> recreated=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=recreated.get();waitEditing(a);shadowOf(Looper.getMainLooper()).idle();
            assertNull(field(a,"current"));assertEquals(1,checks.get());
        }
    }
    @Test public void pendingUpdateWaitsForBusyAndNotDestroyed() throws Exception {
        Settings s=new Settings();s.english=true;s.save(app);
        UpdateChecker.Release release=new UpdateChecker.Release("9.8.7","android-v9.8.7");
        MainActivity.updateRequested=true;
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            Field busy=MainActivity.class.getDeclaredField("busy");busy.setAccessible(true);busy.setBoolean(a,true);
            MainActivity.pendingUpdate=release;
            shadowOf(Looper.getMainLooper()).idleFor(1,TimeUnit.SECONDS);
            assertTrue((Boolean)field(a,"busy"));assertNull(field(a,"current"));
            busy.setBoolean(a,false);
            shadowOf(Looper.getMainLooper()).idleFor(1,TimeUnit.SECONDS);
            Dialog dialog=(Dialog)field(a,"current");
            assertNotNull(dialog);assertTrue(dialog.isShowing());
        }
        MainActivity.pendingUpdate=null;MainActivity.updateOffered="";MainActivity.updateRequested=false;
        java.util.concurrent.atomic.AtomicInteger checks=new java.util.concurrent.atomic.AtomicInteger();
        MainActivity.updateFetcher=current->{checks.incrementAndGet();return release;};
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            controller.pause().destroy();
            for(int i=0;i<200 && checks.get()==0;i++){
                Thread.sleep(10);shadowOf(Looper.getMainLooper()).idle();
            }
            shadowOf(Looper.getMainLooper()).idle();
            assertEquals(1,checks.get());assertTrue(a.isDestroyed());assertNull(field(a,"current"));
        }
    }
    @Test public void advancedProxyShowsSystemRulesInBothLanguages() throws Exception {
        Settings s=new Settings();s.english=true;s.advanced=true;s.proxy=true;s.policy=1;s.apps.add("app.test");
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            assertTrue(((android.view.View)field(a,"vpnFields")).isShown());
            for(String name:new String[]{"rule","applications","dnsRow","mtuRow"})
                assertTrue(name,((android.view.View)field(a,name)).isShown());
            PhoneUi.Setting rule=(PhoneUi.Setting)field(a,"rule"),dns=(PhoneUi.Setting)field(a,"dnsRow");
            assertEquals("Route through proxy",rule.label.getText().toString());
            assertEquals("Selected apps only",rule.value.getText().toString());
            assertEquals("DNS through proxy",dns.label.getText().toString());
            String scope=((TextView)field(a,"scope")).getText().toString();
            assertTrue(scope.contains("System proxy") && scope.contains("Selected apps only"));
            assertTrue(scope.contains("HTTP / SOCKS5 · 127.0.0.1:10888") && scope.contains("username j0vp"));
            assertFalse(scope.contains("Only apps configured to use the proxy"));
            assertFalse(((android.view.View)((android.view.View)field(a,"bootRow")).getParent()).isShown());
            assertTrue(rule.performClick());shadowOf(Looper.getMainLooper()).idle();
            Dialog chooser=(Dialog)field(a,"current");assertNotNull(chooser);
            java.util.ArrayList<android.view.View> help=new java.util.ArrayList<>();
            chooser.getWindow().getDecorView().findViewsWithText(help,"system proxy",android.view.View.FIND_VIEWS_WITH_TEXT);
            assertFalse(help.isEmpty());chooser.dismiss();
            assertTrue(((Button)field(a,"lang")).performClick());waitEditing(a);
            rule=(PhoneUi.Setting)field(a,"rule");dns=(PhoneUi.Setting)field(a,"dnsRow");
            assertEquals("Через прокси",rule.label.getText().toString());
            assertEquals("Только выбранные",rule.value.getText().toString());
            assertEquals("DNS через прокси",dns.label.getText().toString());
            scope=((TextView)field(a,"scope")).getText().toString();
            assertTrue(scope.contains("Системный прокси") && scope.contains("Только выбранные"));
            assertTrue(scope.contains("логин j0vp") && scope.contains("Пароль доступен после подключения"));
            assertFalse(scope.contains("Только для приложений с настройкой прокси"));
        }
    }
    @Test public void simpleProxyAndPassword() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");
        s.fragment=2;s.policy=1;s.apps.add("app.test");s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            for(String option:new String[]{"advanced","proxy","simple"}){
                ((Button)field(a,option)).performClick();waitEditing(a);
            }
            Settings saved=Settings.load(app);
            assertFalse(saved.advanced);assertTrue(saved.proxy);assertEquals(2,saved.fragment);
            assertEquals(0,saved.policy);assertEquals(s.apps,saved.apps);assertFalse(saved.readyForBoot());
            String scope=((TextView)field(a,"scope")).getText().toString();
            assertTrue(scope.contains("System proxy · All apps"));
            assertTrue(scope.contains("HTTP / SOCKS5 · 127.0.0.1:10888") && scope.contains("username j0vp"));
            assertFalse(scope.contains("Only apps configured to use the proxy"));
            state=UP;proxyMode=true;proxyPassword="test-password";ping=37;
            shadowOf(android.os.Looper.getMainLooper()).idleFor(1,java.util.concurrent.TimeUnit.SECONDS);
            assertEquals("Proxy active · TCP 37 ms",body(NotificationUi.build(app,true,false,-1)));
            TextView secret=(TextView)field(a,"password");
            assertEquals("",secret.getText().toString());
            Button show=(Button)field(a,"reveal");assertTrue(show.isShown());show.performClick();
            assertEquals(proxyPassword,secret.getText().toString());
            shadowOf(android.os.Looper.getMainLooper()).idleFor(21,java.util.concurrent.TimeUnit.SECONDS);
            assertEquals("",secret.getText().toString());
            show.performClick();controller.pause();
            assertEquals("",secret.getText().toString());
        }
    }
    private void addLauncherApp(){
        android.content.pm.ResolveInfo row=new android.content.pm.ResolveInfo();
        row.activityInfo=new android.content.pm.ActivityInfo();
        row.activityInfo.packageName="example.app";row.activityInfo.name="ExampleActivity";
        row.activityInfo.enabled=true;row.activityInfo.exported=true;row.activityInfo.nonLocalizedLabel="Example";
        row.activityInfo.applicationInfo=new android.content.pm.ApplicationInfo();
        row.activityInfo.applicationInfo.packageName="example.app";
        Intent launcher=new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        shadowOf(app.getPackageManager()).addResolveInfoForIntent(launcher,row);
    }
    private Dialog waitDialog(MainActivity a) throws Exception {
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            Dialog dialog=(Dialog)field(a,"current");
            if(dialog!=null && dialog.isShowing())return dialog;
            Thread.sleep(10);
        }
        fail("No application picker");
        return null;
    }
    @Test public void proxyEmptyAppPolicyOpensPickerBeforeConsentOrStart() throws Exception {
        addLauncherApp();shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
        for(int policy=1;policy<=2;policy++){
            Settings s=new Settings();s.english=true;s.advanced=true;s.proxy=true;s.policy=policy;
            s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");s.save(app);
            try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
                MainActivity a=controller.get();waitEditing(a);
                assertTrue(((Button)field(a,"connect")).performClick());
                Dialog picker=waitDialog(a);assertNotNull(listIn(picker.getWindow().getDecorView()));
                assertNull(shadowOf(app).getNextStartedActivity());
                assertNull(shadowOf(app).getNextStartedService());
                assertEquals(policy,Settings.load(app).policy);assertTrue(Settings.load(app).apps.isEmpty());
                picker.dismiss();
            }
        }
    }
    @Test public void proxyRequestsVpnConsentWithoutStartingEngine() throws Exception {
        Settings s=new Settings();s.english=true;s.proxy=true;
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");s.save(app);
        shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            assertTrue(((Button)field(a,"connect")).performClick());
            shadowOf(Looper.getMainLooper()).idle();
            org.robolectric.shadows.ShadowActivity.IntentForResult consent=shadowOf(a).getNextStartedActivityForResult();
            assertNotNull(consent);assertEquals("request.VPN",consent.intent.getAction());assertEquals(31,consent.requestCode);
            assertNull(shadowOf(app).getNextStartedService());
        }
    }
    @Test public void modeSwitchesKeepUiQuietAndStable() throws Exception {
        Settings s=new Settings();s.english=true;s.advanced=true;s.policy=1;s.apps.add("app.test");
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            String[] names={"scroll","board","preferences","vpnFields","rule","scope"};
            Object[] identity=new Object[names.length];
            for(int i=0;i<names.length;i++)identity[i]=field(a,names[i]);

            Button proxy=(Button)field(a,"proxy");
            assertTrue(proxy.performClick());assertQuietStable(a,identity);
            assertTrue(proxy.performClick());assertQuietStable(a,identity); // busy blocks a duplicate save
            waitEditing(a);assertQuietStable(a,identity);
            Settings saved=Settings.load(app);assertTrue(saved.proxy);assertTrue(saved.advanced);assertEquals(1,saved.policy);
            assertTrue(((android.view.View)field(a,"vpnFields")).isShown());
            assertEquals("Route through proxy",((PhoneUi.Setting)field(a,"rule")).label.getText().toString());
            assertTrue(((TextView)field(a,"scope")).getText().toString().contains("System proxy"));

            assertTrue(((Button)field(a,"simple")).performClick());assertQuietStable(a,identity);
            waitEditing(a);assertQuietStable(a,identity);
            saved=Settings.load(app);assertTrue(saved.proxy);assertFalse(saved.advanced);assertEquals(0,saved.policy);
            assertFalse(((android.view.View)field(a,"vpnFields")).isShown());
            assertTrue(((android.view.View)field(a,"scope")).isShown());
            assertTrue(((TextView)field(a,"scope")).getText().toString().contains("System proxy · All apps"));

            assertTrue(((Button)field(a,"advanced")).performClick());assertQuietStable(a,identity);
            waitEditing(a);assertQuietStable(a,identity);
            saved=Settings.load(app);assertTrue(saved.proxy);assertTrue(saved.advanced);assertEquals(0,saved.policy);
            assertTrue(((android.view.View)field(a,"vpnFields")).isShown());
            assertEquals("Route through proxy",((PhoneUi.Setting)field(a,"rule")).label.getText().toString());
            assertNull(shadowOf(app).getNextStartedService());
        }
    }
    @Test public void quickConnectSettingsPersist() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@one.example.org:443?security=tls#One\ntrojan://synthetic@two.example.org:444?security=tls#Two\nhy2://synthetic@three.example.org:443#Three");s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            PhoneUi.Setting mode=(PhoneUi.Setting)field(a,"quickModeRow");
            assertEquals("Quick connect",mode.label.getText().toString());assertEquals("Fastest of all",mode.value.getText().toString());
            assertFalse(((android.view.View)field(a,"quickServersRow")).isShown());
            press(a,"quickModeRow","Specific server");
            Dialog picker=(Dialog)field(a,"current");ListView list=listIn(picker.getWindow().getDecorView());assertNotNull(list);assertEquals(3,list.getCount());
            assertTrue(list.performItemClick(list.getAdapter().getView(1,null,list),1,1));waitEditing(a);
            Settings saved=Settings.load(app);assertEquals(QuickConnect.SPECIFIC,saved.quickMode);
            assertEquals(QuickConnect.id(saved.profiles.get(1)),saved.quickServer);
            assertEquals("Two",((PhoneUi.Setting)field(a,"quickServersRow")).value.getText().toString());
            press(a,"quickModeRow","Fastest of selected");
            picker=(Dialog)field(a,"current");list=listIn(picker.getWindow().getDecorView());assertNotNull(list);
            assertTrue(list.performItemClick(list.getAdapter().getView(0,null,list),0,0));
            assertTrue(list.performItemClick(list.getAdapter().getView(2,null,list),2,2));
            assertTrue(action(picker,"Save").performClick());waitEditing(a);
            saved=Settings.load(app);assertEquals(QuickConnect.BEST_SELECTED,saved.quickMode);assertEquals(2,saved.quickServers.size());
            assertTrue(saved.quickServers.contains(QuickConnect.id(saved.profiles.get(0))));
            assertTrue(saved.quickServers.contains(QuickConnect.id(saved.profiles.get(2))));
            assertTrue(((Button)field(a,"lang")).performClick());waitEditing(a);
            mode=(PhoneUi.Setting)field(a,"quickModeRow");
            assertEquals("Быстрое подключение",mode.label.getText().toString());assertEquals("Лучший из выбранных",mode.value.getText().toString());
            assertEquals("Серверы плитки",((PhoneUi.Setting)field(a,"quickServersRow")).label.getText().toString());
            assertNull(shadowOf(app).getNextStartedService());
        }
    }
    private void waitTile(QuickTileService service,int state,String subtitle) throws Exception {
        service.onStartListening();
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            android.service.quicksettings.Tile tile=service.getQsTile();
            if(tile!=null && tile.getState()==state){
                CharSequence actual=tile.getSubtitle();
                if(actual!=null && subtitle.contentEquals(actual))return;
            }
            Thread.sleep(10);
        }
        fail("Tile state not updated: "+state+" / "+subtitle);
    }
    @Test public void quickTileStatesAndCommands() throws Exception {
        Settings empty=new Settings();empty.english=true;empty.save(app);
        org.robolectric.android.controller.ServiceController<QuickTileService> controller=Robolectric.buildService(QuickTileService.class).create();
        QuickTileService service=controller.get();
        waitTile(service,android.service.quicksettings.Tile.STATE_UNAVAILABLE,"Choose a server in J0Vpn");
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@one.example.org:443?security=tls#One");s.save(app);
        waitTile(service,android.service.quicksettings.Tile.STATE_INACTIVE,"Fastest of all");
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
        waitTile(service,android.service.quicksettings.Tile.STATE_INACTIVE,"Tap to grant VPN access");
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(null);
        state=CONNECTING;waitTile(service,android.service.quicksettings.Tile.STATE_ACTIVE,"Connecting…");
        state=UP;currentName="One";waitTile(service,android.service.quicksettings.Tile.STATE_ACTIVE,"One");
        state=OFF;currentName="";service.onClick();
        assertNotNull(ShadowTileService.collapsed);
        assertEquals(new ComponentName(app,MainActivity.class),ShadowTileService.collapsed.getComponent());
        assertTrue(ShadowTileService.collapsed.getBooleanExtra(QuickTileService.EXTRA_QUICK_CONNECT,false));
        state=UP;ShadowTileService.collapsed=null;service.onClick();
        Intent stop=shadowOf(app).getNextStartedService();assertNotNull(stop);assertEquals(STOP,stop.getAction());
        assertNull(ShadowTileService.collapsed);controller.destroy();
    }
    @Test public void quickConnectMeasuresChoosesAndUsesConsent() throws Exception {
        Settings s=new Settings();s.english=true;s.quickMode=QuickConnect.BEST_SELECTED;
        s.importText("trojan://synthetic@one.example.org:443?security=tls#One\ntrojan://synthetic@two.example.org:444?security=tls#Two\nhy2://synthetic@three.example.org:443#Three");
        s.quickServers.add(QuickConnect.id(s.profiles.get(0)));s.quickServers.add(QuickConnect.id(s.profiles.get(2)));s.save(app);
        shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS);
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();waitEditing(a);
            a.measureLatency=p->p.name.equals("One")?40:p.name.equals("Three")?5:999;
            a.onNewIntent(new Intent(app,MainActivity.class).putExtra(QuickTileService.EXTRA_QUICK_CONNECT,true));
            for(int i=0;i<200 && Settings.load(app).selected!=2;i++){
                shadowOf(Looper.getMainLooper()).idle();Thread.sleep(10);
            }
            shadowOf(Looper.getMainLooper()).idle();
            assertEquals(2,Settings.load(app).selected);
            org.robolectric.shadows.ShadowActivity.IntentForResult consent=shadowOf(a).getNextStartedActivityForResult();
            assertNotNull(consent);assertEquals("request.VPN",consent.intent.getAction());assertEquals(31,consent.requestCode);
            assertNull(shadowOf(app).getNextStartedService());
            a.onActivityResult(31,Activity.RESULT_CANCELED,null);shadowOf(Looper.getMainLooper()).idle();
            assertNull(shadowOf(app).getNextStartedService());
            assertTrue(((TextView)field(a,"note")).getText().toString().contains("VPN permission"));
        }
    }
    @Test public void choicesPersist() throws Exception {
        Settings s=new Settings();s.english=true;
        s.importText("trojan://synthetic@node.example.org:443?sni=localhost#Local");
        s.save(app);
        try(ActivityController<MainActivity> controller=Robolectric.buildActivity(MainActivity.class).setup()){
            MainActivity a=controller.get();
            waitEditing(a);
            assertTrue(((Button)field(a,"simple")).isSelected());
            assertFalse(((android.view.View)field(a,"fragmentRow")).isShown());
            ((Button)field(a,"advanced")).performClick();waitEditing(a);
            assertTrue(Settings.load(app).advanced);
            assertTrue(((android.view.View)field(a,"fragmentRow")).isShown());
            press(a,"fragmentRow","Four parts");
            waitEditing(a);
            assertEquals(2,Settings.load(app).fragment);
            press(a,"bootRow","Cancel");assertFalse(BootReceiver.enabled(app));
            org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
            press(a,"bootRow","Enable");assertFalse(BootReceiver.enabled(app));
            org.robolectric.shadows.ShadowVpnService.setPrepareResult(null);
            press(a,"bootRow","Enable");assertTrue(BootReceiver.enabled(app));
            org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
            press(a,"bootRow","Disable");assertFalse(BootReceiver.enabled(app));
            assertNull(shadowOf(app).getNextStartedActivity());
            assertNull(shadowOf(app).getNextStartedService());
        }
    }
    private Intent boot() throws Exception {
        BootReceiver receiver=new BootReceiver();
        Class<?> pending=org.robolectric.shadows.ShadowBroadcastPendingResult.class;
        java.lang.reflect.Method create=pending.getDeclaredMethod("create",int.class,String.class,Bundle.class,boolean.class);
        create.setAccessible(true);
        BroadcastReceiver.PendingResult token=(BroadcastReceiver.PendingResult)create.invoke(null,0,null,null,false);
        receiver.setPendingResult(token);
        receiver.onReceive(app,new Intent(Intent.ACTION_BOOT_COMPLETED));
        org.robolectric.shadows.ShadowBroadcastPendingResult result=org.robolectric.shadow.api.Shadow.extract(token);
        result.getFuture().get(6,TimeUnit.SECONDS);
        return shadowOf(app).getNextStartedService();
    }
    @Test public void bootTrigger() throws Exception {
        assertFalse(BootReceiver.enabled(app));
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(null);
        Settings s=new Settings();
        s.importText("trojan://synthetic@node.example.org:443?security=tls#profile");
        s.save(app);
        assertNull(boot());
        BootReceiver.enable(app,true);
        assertTrue(BootReceiver.enabled(app));
        new BootReceiver().onReceive(app,new Intent(Intent.ACTION_MY_PACKAGE_REPLACED));
        assertNull(shadowOf(app).getNextStartedService());
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(new Intent("request.VPN"));
        assertNull(boot());
        assertNull(shadowOf(app).getNextStartedActivity());
        org.robolectric.shadows.ShadowVpnService.setPrepareResult(null);
        state=PAUSED;assertNull(boot());state=OFF;
        Intent launch=boot();
        assertNotNull(launch);
        assertEquals(START,launch.getAction());
        assertEquals(new ComponentName(app,VpnController.class),launch.getComponent());
        assertNull(launch.getExtras());
        assertNull(launch.getData());
        s.clear();s.save(app);assertNull(boot());
        MemoryVault.contents=new byte[]{4,5,6};assertNull(boot());
        BootReceiver.enable(app,false);
        assertFalse(BootReceiver.enabled(app));
    }
}
