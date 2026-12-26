package app.j0vpn;

import android.app.NotificationManager;
import android.content.Context;
import android.content.Intent;
import android.net.VpnService;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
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
    public static final int OFF = 0, CONNECTING = 1, UP = 2, PAUSED = 3, ERROR = 4;
    public static volatile int state = OFF, ping = -1;
    public static volatile String currentName = "", message = "";
    public static volatile long since = 0;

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
    private static boolean english;
    private static boolean languageKnown;
    private boolean icmp, foreground, ended;
    private int transition = -1;
    private volatile long generation;
    private ScheduledFuture<?> timer;
    // Never access this field from a notification callback or the main thread.
    private CoreEngine engine;
    private final Runnable pausedCheck = this::checkPausedVisibility;

    public static void command(Context context, String action) {
        Context c = context.getApplicationContext();
        if (Looper.myLooper() != Looper.getMainLooper()) {
            MAIN.post(() -> command(c, action));
            return;
        }
        if (STOP.equals(action) && owner == null && (state == PAUSED || state == ERROR)) {
            publish(OFF, "");
            return;
        }
        if (!START.equals(action) && !RESUME.equals(action) &&
                !PAUSE.equals(action) && !STOP.equals(action)) return;
        if (RESUME.equals(action) && state != PAUSED) return;
        Intent intent = new Intent(c, VpnController.class).setAction(action);
        try {
            if (START.equals(action) || RESUME.equals(action)) c.startForegroundService(intent);
            else c.startService(intent);
        } catch (RuntimeException unavailable) {
            if (owner == null) {
                detectLanguage(c);
                publish(ERROR, text("Не удалось запустить службу VPN.", "Could not start the VPN service."));
            } else if (STOP.equals(action)) owner.finish(OFF, "");
        }
    }

    private static void detectLanguage(Context c) {
        if (!languageKnown) english = !"ru".equals(
                c.getResources().getConfiguration().getLocales().get(0).getLanguage());
    }

    private static String text(String ru, String en) { return english ? en : ru; }

    private static void publish(int next, String status) {
        ping = -1;
        since = next == UP ? SystemClock.elapsedRealtime() : 0;
        if (next != UP && next != PAUSED) currentName = "";
        message = status;
        state = next;
    }

    @Override public void onCreate() {
        super.onCreate();
        owner = this;
        detectLanguage(this);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? null : intent.getAction();
        if (STOP.equals(action)) {
            finish(OFF, "");
        } else if (PAUSE.equals(action) && transition == -1 && (state == UP || state == CONNECTING)) {
            finish(PAUSED, "");
        } else if (transition == -1 && !ended && state != UP && state != CONNECTING &&
                (START.equals(action) || (RESUME.equals(action) && state == PAUSED))) {
            begin();
        } else if (!foreground && transition == -1) {
            // No implicit reconnect after process death or a stale notification tap.
            stopSelfResult(startId);
        }
        return START_NOT_STICKY;
    }

    private void begin() {
        MAIN.removeCallbacks(pausedCheck);
        final long token = ++generation;
        publish(CONNECTING, "");
        try {
            NotificationUi.channel(this, english);
            startForeground(NotificationUi.ID, NotificationUi.build(this, english, false, -1));
            foreground = true;
        } catch (RuntimeException denied) {
            finish(ERROR, text("Android не разрешил запуск VPN.", "Android did not allow the VPN to start."));
            return;
        }
        WORK.execute(() -> connect(token));
    }

    private void connect(long token) {
        if (generation != token) return;
        try {
            Settings settings = Settings.load(this);
            Profile selected = settings.selectedProfile();
            final boolean en = settings.english;
            final String name = selected == null ? "" : NotificationUi.label(selected.name, en);
            MAIN.post(() -> {
                if (!current(token)) return;
                english = en;
                languageKnown = true;
                currentName = name;
                try { NotificationUi.channel(this, english); } catch (RuntimeException ignored) {}
                updateNotification();
            });
            if (selected == null) {
                failure(token, "Выберите сервер.", "Select a server.");
                return;
            }
            if (VpnService.prepare(this) != null) {
                failure(token, "Подтвердите разрешение на VPN в приложении.", "Grant VPN permission in the app.");
                return;
            }
            if (generation != token) return;
            engine = new CoreEngine();
            engine.start(this, settings, selected);
            // STOP/PAUSE may have been delivered during start(). Its close is queued behind us.
            if (generation != token || !engineRunning(token)) return;
            boolean useIcmp = "hysteria2".equalsIgnoreCase(selected.protocol);
            MAIN.post(() -> {
                if (!current(token)) return;
                icmp = useIcmp;
                publish(UP, "");
                updateNotification();
                timer = WORK.scheduleWithFixedDelay(() -> measure(token), 0, 30, TimeUnit.SECONDS);
            });
        } catch (Exception | LinkageError failure) {
            failure(token, "Не удалось запустить VPN. Проверьте профиль и сеть.",
                    "Could not start VPN. Check the profile and network.");
        }
    }

    private boolean engineRunning(long token) {
        try {
            if (engine != null && engine.running()) return true;
        } catch (Exception | LinkageError unavailable) {
            // Report only a generic failure. Native errors can contain profile data.
        }
        failure(token, "VPN остановлен. Трафик может идти напрямую.",
                "VPN stopped. Traffic may now go directly to the network.");
        return false;
    }

    private void measure(long token) {
        if (generation != token || !engineRunning(token)) return;
        int ms;
        try { ms = engine.latencyMs(); }
        catch (Exception | LinkageError unavailable) { ms = -1; }
        if (generation != token || (ms < 0 && !engineRunning(token))) return;
        final int value = ms < 0 ? -1 : ms;
        MAIN.post(() -> {
            if (!current(token) || state != UP) return;
            ping = value;
            updateNotification();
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
    }

    // Always queued after any in-flight start or latency call. A new generation
    // invalidates all older callbacks, including callbacks already on the main queue.
    private void finish(int next, String reason) {
        if (ended || owner != this) return;
        if (transition == OFF || (transition != -1 && next != OFF)) return;
        transition = next;
        MAIN.removeCallbacks(pausedCheck);
        final long token = ++generation;
        cancelMeasurements();
        updateNotification();
        WORK.execute(() -> {
            boolean clean = closeEngine();
            MAIN.post(() -> {
                if (!current(token)) return;
                transition = -1;
                if (clean) publish(next, reason);
                else publish(ERROR, text("Не удалось корректно завершить VPN.", "Could not cleanly stop the VPN."));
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