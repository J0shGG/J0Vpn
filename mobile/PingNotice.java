package app.j0vpn;

/** Temporary manual-ping text shown instead of the regular session summary. */
final class PingNotice {
    static final int NONE = 0, MEASURING = 1, RESULT = 2, ERROR = 3, NO_SERVER = 4;
    static final long DISPLAY_MS = 8000;

    private PingNotice() {}

    static int completed(int latencyMs) {
        return latencyMs >= 0 ? RESULT : ERROR;
    }

    static String body(boolean english, boolean icmp, int notice, int latencyMs) {
        switch (notice) {
            case MEASURING:
                return english ? "Measuring ping…" : "Измерение пинга…";
            case RESULT:
                return (english ? "Ping · " : "Пинг · ") + (icmp ? "ICMP " : "TCP ")
                        + Math.max(0, latencyMs) + (english ? " ms" : " мс");
            case ERROR:
                return english ? "Ping failed · timeout or server unavailable"
                        : "Ошибка пинга · таймаут или сервер недоступен";
            case NO_SERVER:
                return english ? "Ping unavailable · no current server"
                        : "Пинг недоступен · нет текущего сервера";
            default:
                return null;
        }
    }
}
