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
@Config(sdk=35,shadows={NotificationTest.MemoryVault.class},instrumentedPackages={"app.j0vpn"},packageName="app.j0vpn",qualifiers="en-rUS-w390dp-h844dp-port-xhdpi")
@LooperMode(LooperMode.Mode.PAUSED)

public class NotificationTest {
    // AndroidKeyStore is a device service, unavailable on a desktop JVM.
    @Implements(value=ProfileVault.class,isInAndroidSdk=false)
    public static class MemoryVault {
        static volatile byte[] contents;
        @Implementation public static byte[] read(Context c) { return contents==null ? null : contents.clone(); }
        @Implementation public static void write(Context c, byte[] bytes) { contents=bytes.clone(); }
    }
    Application app;
    @Before public void before() {
        app=RuntimeEnvironment.getApplication();
        proxyMode=false;proxyPassword="";
        state=OFF; ping=-1; currentName=""; message="";rxSpeed=txSpeed=0;
        MainActivity.updateFetcher=current->null;
        MainActivity.pendingUpdate=null;MainActivity.updateRequested=false;MainActivity.updateOffered="";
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
        assertEquals(2,n.actions.length);
        action(n,0,"Pause",PAUSE);action(n,1,"Disconnect",STOP);
        ping=52;
        Notification ru=NotificationUi.build(app,false,true,-1);
        assertEquals("VPN включён · ICMP 52 мс",body(ru));
        action(ru,0,"Пауза",PAUSE);action(ru,1,"Отключить",STOP);
        ping=-1;assertEquals("VPN active · TCP —",body(NotificationUi.build(app,true,false,-1)));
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
    private static void waitEditing(MainActivity a) throws Exception {
        for(int i=0;i<200;i++){
            shadowOf(Looper.getMainLooper()).idle();
            if(Boolean.FALSE.equals(field(a,"busy")) && field(a,"config")!=null)return;
            Thread.sleep(10);
        }
        fail("No editable activity");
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
            assertEquals(s.apps,saved.apps);assertFalse(saved.readyForBoot());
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
