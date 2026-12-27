package app.j0vpn;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.drawable.Icon;
import android.os.Build;

/** The notification contains no profile data beyond a short display label. */
final class NotificationUi {
    static final int ID = 7301;
    private static final String CHANNEL = "j0vpn.session";
    private static final int FLAGS = PendingIntent.FLAG_IMMUTABLE;

    private NotificationUi() {}

    static boolean visible(Context c) {
        if (Build.VERSION.SDK_INT >= 33 &&
                c.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                        != PackageManager.PERMISSION_GRANTED) return false;
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (nm == null || !nm.areNotificationsEnabled()) return false;
        NotificationChannel channel = nm.getNotificationChannel(CHANNEL);
        return channel != null && channel.getImportance() != NotificationManager.IMPORTANCE_NONE;
    }

    static void channel(Context c, boolean en) {
        NotificationChannel channel = new NotificationChannel(CHANNEL,
                VpnController.proxyMode ? (en ? "Proxy session" : "Подключение прокси")
                        : (en ? "VPN session" : "Подключение VPN"), NotificationManager.IMPORTANCE_LOW);
        channel.setLockscreenVisibility(Notification.VISIBILITY_SECRET);
        channel.setShowBadge(false);
        channel.enableVibration(false);
        channel.setSound(null, null);
        c.getSystemService(NotificationManager.class).createNotificationChannel(channel);
    }

    static String label(String name, boolean en) {
        String fallback = VpnController.proxyMode ? (en ? "Proxy server" : "Прокси-сервер")
                : (en ? "VPN server" : "Сервер VPN");
        if (name == null || name.length() > 256) return fallback;
        String text = name.replaceAll("[\\p{Cc}\\p{Cf}]", "").trim();
        if (text.isEmpty() || text.contains("://") || text.contains("@") || text.contains("?")
                || text.matches(".*[A-Za-z0-9_+/=-]{32,}.*")) return fallback;
        return text.codePointCount(0, text.length()) > 52
                ? text.substring(0, text.offsetByCodePoints(0, 51)) + "…" : text;
    }

    private static Notification.Action action(Context c, int icon, String title, String action) {
        Intent command = new Intent(c, VpnController.class).setAction(action);
        PendingIntent sent = PendingIntent.getService(c, 0, command, FLAGS);
        Notification.Action.Builder builder = new Notification.Action.Builder(
                Icon.createWithResource(c, icon), title, sent);
        if (Build.VERSION.SDK_INT >= 31) builder.setAuthenticationRequired(true);
        return builder.build();
    }

    static Notification build(Context c, boolean en, boolean icmp, int transition) {
        int state = VpnController.state;
        boolean proxy = VpnController.proxyMode;
        int ms = VpnController.ping;
        String title = "J0Vpn";
        if (!VpnController.currentName.isEmpty()) title += " · " + VpnController.currentName;
        String body;
        if (transition == VpnController.PAUSED) body = en ? "Pausing…" : "Приостановка…";
        else if (transition != -1) body = en ? "Disconnecting…" : "Отключение…";
        else if (state == VpnController.PAUSED) {
            body = proxy ? (en ? "Paused · Proxy is off" : "Пауза · Прокси выключен")
                    : (en ? "Paused · VPN is off" : "Пауза · VPN выключен");
        } else if (state == VpnController.UP) {
            String notice = PingNotice.body(en, icmp, VpnController.pingNotice, ms);
            if (notice != null) body = notice;
            else {
                String latency = ms < 0 ? "—" : ms + (en ? " ms" : " мс");
                String active = proxy ? (en ? "Proxy active" : "Прокси включён") : (en ? "VPN active" : "VPN включён");
                body = active + " · " + (icmp ? "ICMP " : "TCP ") + latency;
            }
        } else body = proxy ? (en ? "Starting proxy…" : "Запуск прокси…") : (en ? "Connecting…" : "Подключение…");

        Intent open = new Intent(c, MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        Notification.Builder b = new Notification.Builder(c, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle(title).setContentText(body)
                .setContentIntent(PendingIntent.getActivity(c, 0, open, FLAGS))
                .setCategory(Notification.CATEGORY_SERVICE)
                .setVisibility(Notification.VISIBILITY_SECRET)
                .setOnlyAlertOnce(true).setOngoing(true).setLocalOnly(true).setShowWhen(false);
        if (Build.VERSION.SDK_INT >= 31)
            b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        if (transition == -1) {
            if (state == VpnController.UP) {
                b.addAction(action(c, android.R.drawable.ic_media_pause,
                        en ? "Pause" : "Пауза", VpnController.PAUSE));
            } else if (state == VpnController.PAUSED) {
                b.addAction(action(c, android.R.drawable.ic_media_play,
                        en ? "Resume" : "Продолжить", VpnController.RESUME));
            }
            if (state == VpnController.UP) {
                b.addAction(action(c, android.R.drawable.ic_menu_search,
                        en ? "Ping" : "Пинг", VpnController.PING));
            }
        }
        if (transition == -1 || transition == VpnController.PAUSED) {
            b.addAction(action(c, android.R.drawable.ic_menu_close_clear_cancel,
                    en ? "Disconnect" : "Отключить", VpnController.STOP));
        }
        return b.build();
    }
}
