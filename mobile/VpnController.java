package app.j0vpn;

import android.app.NotificationManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.TrafficStats;
import android.net.VpnService;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Base64;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.ScheduledThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/** Commands and the published snapshot are handled on the main thread.
 * All engine operations run on a single queue, even across service recreation. */
public final class VpnController extends VpnService {
    public static final String START = "app.j0vpn.START";
    public static final String PAUSE = "app.j0vpn.PAUSE";
    public static final String RESUME = "app.j0vpn.RESUME";
    public static final String STOP = "app.j0vpn.STOP";
    public static final String PING = "app.j0vpn.PING";
    public static final int OFF = 0, CONNECTING = 1, UP = 2, PAUSED = 3, ERROR = 4;
    public static volatile int state = OFF, ping = -1;
    static volatile int pingNotice = PingNotice.NONE;
    public static volatile String currentName = "", message = "";
    static volatile boolean proxyMode;
    static volatile String proxyPassword = "";
    public static volatile long since = 0;
    public static volatile long rxSpeed = 0, txSpeed = 0;

    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final ScheduledThreadPoolExecutor WORK = new ScheduledThreadPoolExecutor(1, r -> {
        Thread thread = new Thread(r, "J0Vpn-session");
        thread.setDaemon(true);
        return thread;
    });
    static {
        WORK.setRemoveOnCancelPolicy(true);
        WORK.setKeepAliveTime(15, TimeUnit.SECONDS);
        WORK.allowCoreThreadTimeOut(true);
    }

    private static VpnController owner;
    private static Context application;
    // Keep only a fingerprint while paused, not a copy of the server credentials.
    private static byte[] sessionProfile;
    private static boolean english;
    private static boolean languageKnown;
    private boolean icmp, foreground, ended;
    private int transition = -1;
    private volatile long generation;
    private ScheduledFuture<?> timer, transferTimer;
    private TransferStats.Meter transferMeter = new TransferStats.Meter();
    private boolean pingBusy;
    private long pingSequence;
    private Runnable pingExpiry;
    // Tests can replace the call, while production still probes the active engine.
    java.util.function.ToIntFunction<CoreEngine> activeLatency =
            current -> current == null ? -1 : current.latencyMs();
    // Never access this field from a notification callback or the main thread.
    private CoreEngine engine;
    private final Runnable pausedCheck = this::checkPausedVisibility;

    public static void command(Context context, String action, boolean proxy) {
        Context c = context.getApplicationContext();
        application = c;
        if (Looper.myLooper() != Looper.getMainLooper()) {
            MAIN.post(() -> command(c, action, proxy));
            return;
        }
        if (STOP.equals(action) && owner == null && (state == PAUSED || state == ERROR)) {
            publish(OFF, "");
            return;
        }
        if (!START.equals(action) && !RESUME.equals(action) && !PING.equals(action) &&
                !PAUSE.equals(action) && !STOP.equals(action)) return;
        if (RESUME.equals(action) && state != PAUSED) return;
        if (PING.equals(action) && (owner == null || state != UP)) return;
        Intent intent = new Intent(c, VpnController.class).setAction(action);
        if (START.equals(action) && proxy) intent.putExtra("proxy", true);
        try {
            if (START.equals(action) || RESUME.equals(action)) c.startForegroundService(intent);
            else c.startService(intent);
        } catch (RuntimeException unavailable) {
            if (owner == null) {
                detectLanguage(c);
                publish(ERROR, text("Не удалось запустить службу.", "Could not start the service."));
            } else if (STOP.equals(action)) owner.finish(OFF, "");
        }
    }

    private static void detectLanguage(Context c) {
        if (!languageKnown) english = !"ru".equals(
                c.getResources().getConfiguration().getLocales().get(0).getLanguage());
    }

    private static String text(String ru, String en) { return english ? en : ru; }

    private static void publish(int next, String status) {
        if (next != UP) proxyPassword = "";
        if (next == OFF || next == ERROR) {
            proxyMode = false;
            sessionProfile = null;
        }
        ping = -1;
        pingNotice = PingNotice.NONE;
        if (next != UP) rxSpeed = txSpeed = 0;
        since = next == UP ? SystemClock.elapsedRealtime() : 0;
        if (next != UP && next != PAUSED) currentName = "";
        message = status;
        state = next;
        // Active tiles refresh only when the platform offers a listening tile.
        if (application != null) QuickTileService.refresh(application);
    }

    @Override public void onCreate() {
        super.onCreate();
        owner = this;
        application = getApplicationContext();
        detectLanguage(this);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? null : intent.getAction();
        if (STOP.equals(action)) {
            finish(OFF, "");
        } else if (PAUSE.equals(action) && transition == -1 && (state == UP || state == CONNECTING)) {
            finish(PAUSED, "");
        } else if (PING.equals(action)) {
            requestPing();
            if (!foreground) stopSelfResult(startId);
        } else if (transition == -1 && !ended && state != UP && state != CONNECTING &&
                (START.equals(action) || (RESUME.equals(action) && state == PAUSED))) {
            // A notification resume keeps the paused mode. Boot starts VPN only.
            if (START.equals(action)) proxyMode = intent.getBooleanExtra("proxy", false);
            begin(RESUME.equals(action) ? sessionProfile : null);
        } else if (!foreground && transition == -1) {
            // No implicit reconnect after process death or a stale notification tap.
            stopSelfResult(startId);
        }
        return START_NOT_STICKY;
    }

    private void begin(byte[] expectedProfile) {
        MAIN.removeCallbacks(pausedCheck);
        resetPingNotice();
        final long token = ++generation;
        publish(CONNECTING, "");
        try {
            NotificationUi.channel(this, english);
            android.app.Notification notification = NotificationUi.build(this, english, false, -1);
            if (Build.VERSION.SDK_INT >= 34) {
                startForeground(NotificationUi.ID, notification,
                        ServiceInfo.FOREGROUND_SERVICE_TYPE_SYSTEM_EXEMPTED);
            } else startForeground(NotificationUi.ID, notification);
            foreground = true;
        } catch (RuntimeException denied) {
            finish(ERROR, text("Android не разрешил запуск службы.", "Android did not allow the service to start."));
            return;
        }
        WORK.execute(() -> connect(token, expectedProfile));
    }

    private void connect(long token, byte[] expectedProfile) {
        if (generation != token) return;
        try {
            Settings settings = Settings.load(this);
            Profile selected = settings.selectedProfile();
            final boolean en = settings.english;
            if (selected == null) {
                failure(token, "Выберите сервер.", "Select a server.");
                return;
            }
            byte[] fingerprint = MessageDigest.getInstance("SHA-256").digest(selected.link.getBytes(StandardCharsets.UTF_8));
            if (settings.proxy != proxyMode ||
                    (expectedProfile != null && !MessageDigest.isEqual(expectedProfile, fingerprint))) {
                failure(token, "Режим или профиль изменился. Подключитесь снова.", "Mode or profile changed. Connect again.");
                return;
            }
            final String name = NotificationUi.label(selected.name, en);
            MAIN.post(() -> {
                if (!current(token)) return;
                english = en;
                languageKnown = true;
                currentName = name;
                try { NotificationUi.channel(this, english); } catch (RuntimeException ignored) {}
                updateNotification();
            });
            if (VpnService.prepare(this) != null) {
                failure(token, "Подтвердите разрешение на VPN в приложении.", "Grant VPN permission in the app.");
                return;
            }
            if (generation != token) return;
            String password = settings.proxy ? newPassword() : "";
            engine = new CoreEngine();
            engine.start(this, settings, selected, password);
            // STOP/PAUSE may have been delivered during start(). Its close is queued behind us.
            if (generation != token || !engineRunning(token)) return;
            boolean useIcmp = "hysteria2".equalsIgnoreCase(selected.protocol);
            MAIN.post(() -> {
                if (!current(token)) return;
                icmp = useIcmp;
                sessionProfile = fingerprint;
                proxyPassword = password;
                publish(UP, "");
                updateNotification();
                transferMeter = new TransferStats.Meter();
                transferTimer = WORK.scheduleWithFixedDelay(() -> sampleTransfer(token), 0, 1, TimeUnit.SECONDS);
                timer = WORK.scheduleWithFixedDelay(() -> measure(token), 0, 30, TimeUnit.SECONDS);
            });
        } catch (Exception | LinkageError failure) {
            failure(token, "Не удалось подключиться. Проверьте профиль и сеть.",
                    "Could not connect. Check the profile and network.");
        }
    }

    private static String newPassword() {
        byte[] bytes = new byte[18];
        new SecureRandom().nextBytes(bytes);
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }

    private boolean engineRunning(long token) {
        try {
            if (engine != null && engine.running()) return true;
        } catch (Exception | LinkageError unavailable) {
            // Report only a generic failure. Native errors can contain profile data.
        }
        failure(token, "Подключение прервано. Трафик может идти напрямую.",
                "Disconnected. Traffic may now go directly to the network.");
        return false;
    }

    private void measure(long token) {
        if (generation != token || !engineRunning(token)) return;
        int ms;
        try { ms = activeLatency.applyAsInt(engine); }
        catch (Exception | LinkageError unavailable) { ms = -1; }
        if (generation != token || (ms < 0 && !engineRunning(token))) return;
        final int value = ms < 0 ? -1 : ms;
        MAIN.post(() -> {
            if (!current(token) || state != UP) return;
            ping = value;
            updateNotification();
        });
    }

    private void requestPing() {
        if (owner != this || ended || transition != -1 || state != UP || !foreground || pingBusy) return;
        final long token = generation;
        if (currentName.isEmpty()) {
            long sequence = replacePingNotice(PingNotice.NO_SERVER);
            expirePingNotice(token, sequence);
            return;
        }
        pingBusy = true;
        long sequence = replacePingNotice(PingNotice.MEASURING);
        WORK.execute(() -> measureManualPing(token, sequence));
    }

    private void measureManualPing(long token, long sequence) {
        if (generation != token) return;
        int ms;
        // Unlike the periodic health check, a failed manual ping never tears down the session.
        try { ms = activeLatency.applyAsInt(engine); }
        catch (Exception | LinkageError unavailable) { ms = -1; }
        if (generation != token) return;
        final int value = ms < 0 ? -1 : ms;
        MAIN.post(() -> {
            if (!current(token) || sequence != pingSequence || state != UP || transition != -1) return;
            pingBusy = false;
            if (value >= 0) ping = value;
            pingNotice = PingNotice.completed(value);
            updateNotification();
            expirePingNotice(token, sequence);
        });
    }

    private long replacePingNotice(int notice) {
        if (pingExpiry != null) {
            MAIN.removeCallbacks(pingExpiry);
            pingExpiry = null;
        }
        pingNotice = notice;
        updateNotification();
        return ++pingSequence;
    }

    private void expirePingNotice(long token, long sequence) {
        Runnable expiry = () -> {
            if (!current(token) || sequence != pingSequence) return;
            pingExpiry = null;
            pingNotice = PingNotice.NONE;
            updateNotification();
        };
        pingExpiry = expiry;
        MAIN.postDelayed(expiry, PingNotice.DISPLAY_MS);
    }

    private void resetPingNotice() {
        ++pingSequence;
        pingBusy = false;
        pingNotice = PingNotice.NONE;
        if (pingExpiry != null) {
            MAIN.removeCallbacks(pingExpiry);
            pingExpiry = null;
        }
    }

    private void sampleTransfer(long token) {
        if (generation != token || engine == null) return;
        long[] value = {0, 0};
        try {
            // These are this app's network counters, not per-tunnel or per-profile totals.
            // A fresh Meter for every UP session excludes traffic before that session.
            int uid = android.os.Process.myUid();
            long rx = TrafficStats.getUidRxBytes(uid), tx = TrafficStats.getUidTxBytes(uid);
            if (rx >= 0 && tx >= 0) value = transferMeter.sample(rx, tx, SystemClock.elapsedRealtime());
            else transferMeter.reset();
        } catch (Exception | LinkageError unavailable) {
            transferMeter.reset();
        }
        final long[] rate = value;
        MAIN.post(() -> {
            if (!current(token) || state != UP) return;
            rxSpeed = rate[0];
            txSpeed = rate[1];
        });
    }

    private boolean current(long token) {
        return owner == this && !ended && token == generation;
    }

    private void failure(long token, String ru, String en) {
        MAIN.post(() -> { if (current(token)) finish(ERROR, text(ru, en)); });
    }

    private boolean updateNotification() {
        if (!foreground) return false;
        try {
            if (!NotificationUi.visible(this)) return false;
            getSystemService(NotificationManager.class).notify(NotificationUi.ID,
                    NotificationUi.build(this, english, icmp, transition));
            return true;
        } catch (RuntimeException unavailable) {
            return false;
        }
    }

    private void cancelMeasurements() {
        if (timer != null) {
            timer.cancel(false);
            timer = null;
        }
        if (transferTimer != null) {
            transferTimer.cancel(false);
            transferTimer = null;
        }
        transferMeter.reset();
    }

    // Always queued after any in-flight start or latency call. A new generation
    // invalidates all older callbacks, including callbacks already on the main queue.
    private void finish(int next, String reason) {
        if (ended || owner != this) return;
        if (transition == OFF || (transition != -1 && next != OFF)) return;
        transition = next;
        proxyPassword = "";
        MAIN.removeCallbacks(pausedCheck);
        final long token = ++generation;
        resetPingNotice();
        cancelMeasurements();
        updateNotification();
        WORK.execute(() -> {
            boolean clean = closeEngine();
            MAIN.post(() -> {
                if (!current(token)) return;
                transition = -1;
                if (clean) publish(next, reason);
                else publish(ERROR, text("Не удалось корректно отключиться.", "Could not disconnect cleanly."));
                if (state == PAUSED && updateNotification()) {
                    MAIN.postDelayed(pausedCheck, 60000);
                    return;
                }
                endService();
            });
        });
    }

    // Permissions and individual channel settings can change while the engine is paused.
    private void checkPausedVisibility() {
        if (owner != this || ended || state != PAUSED || transition != -1) return;
        try {
            if (NotificationUi.visible(this)) {
                MAIN.postDelayed(pausedCheck, 60000);
                return;
            }
        } catch (RuntimeException unavailable) {
            // No notification controls are available.
        }
        endService();
    }

    private void endService() {
        // Keep the in-process PAUSED snapshot so the activity can resume without a service.
        ended = true;
        if (foreground) {
            stopForeground(STOP_FOREGROUND_REMOVE);
            foreground = false;
        }
        stopSelf();
    }

    private boolean closeEngine() {
        CoreEngine current = engine;
        engine = null;
        if (current == null) return true;
        try { current.close(); return true; }
        catch (Exception | LinkageError failure) { return false; }
    }

    @Override public void onRevoke() {
        // Android may dispatch this on a Binder thread.
        MAIN.post(() -> finish(OFF, ""));
    }

    @Override public void onDestroy() {
        MAIN.removeCallbacks(pausedCheck);
        ++generation;
        resetPingNotice();
        cancelMeasurements();
        WORK.execute(this::closeEngine);
        if (owner == this) {
            if (!ended) publish(OFF, "");
            owner = null;
        }
        ended = true;
        if (foreground) stopForeground(STOP_FOREGROUND_REMOVE);
        super.onDestroy();
    }
}
