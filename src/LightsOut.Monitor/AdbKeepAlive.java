package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.content.SharedPreferences;
import android.net.ConnectivityManager;
import android.net.NetworkInfo;
import lightsout.runtime.ProcessDeadline;
import android.provider.Settings;

import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.function.BooleanSupplier;

/**
 * Keeps wireless ADB reachable.
 *
 * One pass either leaves a working daemon alone or restores it. Every pass is recorded, because the
 * failure that matters here is silent: the switches can be written while the system still refuses to
 * start adbd, and without a trail that looks identical to "it worked".
 *
 * The developer switches are ordinary settings, so the companion only needs WRITE_SECURE_SETTINGS.
 * adbd reacts to the transition, not the value, so each switch is taken to zero and back. Restoring
 * also fails while the display has no network: AdbService then answers "not connected to any
 * wireless network" and leaves the daemon down, so a pass without a live network is skipped instead
 * of writing settings that cannot work.
 */
final class AdbKeepAlive {
    static final int PORT = 5555;
    private static final String PREFERENCES = "guardian";
    private static final String LAST = "last";
    private static final String LAST_AT = "lastAt";
    private static final String FAILURES = "failures";
    private static final String SINCE = "since";
    private static final String HISTORY = "history";
    private static final String ENABLED = "enabled";
    private static final String INTERVAL = "interval";
    private static final String BOOT_AT = "bootAt";
    private static final String BOOT_ACTION = "bootAction";
    private static final String BOOT_COUNT = "bootCount";
    private static final String RESTORE_AT = "restoreAt";
    private static final String RESTORE_COUNT = "restoreCount";
    private static final int HISTORY_LIMIT = 20;
    /** Default gap between passes once the daemon is up; also what a restart waits for. */
    static final int DEFAULT_INTERVAL = 120;
    static final int MIN_INTERVAL = 30;
    static final int MAX_INTERVAL = 3600;

    // adb_wifi_enabled 没有列进来：固件按 BSSID 自己管理它，5G 下会反复被置 0，
    // 而 5555 的 TCP ADB 不依赖它。反复拨它只会制造无意义的设置写入。
    private static final String[] SWITCHES = {
        "development_settings_enabled",
        "adb_enabled"
    };

    private AdbKeepAlive() { }

    /**
     * True when a client can actually reach the ADB port, which means adbd is serving.
     *
     * 早先的写法是反过来：自己 {@code bind()} 5555，绑不上就当作 adbd 在听。在这个固件上这是
     * 假阳性——SELinux 把 5555 归进 adb_port，应用名去 bind 一定被拒（EACCES 归到 IOException），
     * 于是每一轮都报“端口正常”，自愈逻辑一次也没跑过（2026-12-05 实测：adbd 在开机后 268 秒
     * 才由手动开关拉起，而组件在开机后 43 秒就记录了 adbd=up）。
     *
     * 现在改成真的建立一次连接：连得上才算在听。连接后立即关闭，adbd 只会丢掉一个空会话。
     *
     * 这里不能加类锁：探测本身不碰任何共享状态，而 record() 写 SharedPreferences 时要拿同一把
     * 锁，界面线程每两秒探测一次就会被一次保活写入卡住。
     */
    static boolean listening() {
        try (Socket probe = new Socket()) {
            probe.connect(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), PORT), 500);
            return true;
        } catch (Throwable unreachable) {
            // 拒绝、超时、以及没有网络权限都算“没有可用的 daemon”，此时才允许去恢复。
            return false;
        }
    }

    /**
     * One scheduled pass. A listening port means there is nothing to do; otherwise the daemon is
     * restored and the outcome is recorded either way.
     */
    static String check(Context context) {
        long generation = GuardianJobService.stopGeneration();
        return check(context, () -> GuardianJobService.stopGeneration() != generation);
    }

    static String check(Context context, BooleanSupplier cancelled) {
        try (ProcessDeadline deadline = ProcessDeadline.start(15)) {
            return checkOnce(context, cancelled);
        } catch (ProcessDeadline.Busy busy) { return "busy"; }
    }

    private static String checkOnce(Context context, BooleanSupplier cancelled) {
        if (cancelled.getAsBoolean()) return "stopped";
        if (listening()) {
            record(context, "adbd=up");
            return "adbd=up";
        }
        String result;
        if (!online(context)) {
            result = "offline";
        } else {
            try {
                result = restore(context, cancelled);
            } catch (Throwable failure) {
                result = "error=" + failure.getClass().getSimpleName();
            }
        }
        if (cancelled.getAsBoolean()) return "stopped";
        record(context, result);
        return result;
    }

    /**
     * Takes each switch to zero and back, so the system sees the same transition as a user toggle,
     * then waits for the port once. Only Android's settings API is used.
     */
    private static String restore(Context context, BooleanSupplier cancelled) {
        String switches = flip(context, cancelled);
        if (!"ok".equals(switches) || cancelled.getAsBoolean()) return "switches=" + switches;
        boolean up = waitFor(6000, cancelled);
        return "switches=ok adbd=" + (up ? "up" : "down");
    }

    /** Applies the switches without the transition, to check the grant without touching adbd. */
    static String probe(Context context) {
        try (ProcessDeadline deadline = ProcessDeadline.start(15)) {
            return probeSettings(context);
        } catch (ProcessDeadline.Busy busy) { return "busy"; }
    }

    private static String probeSettings(Context context) {
        ContentResolver resolver = context.getContentResolver();
        for (String key : SWITCHES) {
            try {
                Settings.Global.putInt(resolver, key, 1);
                if (Settings.Global.getInt(resolver, key, -1) != 1) return "unconfirmed";
            } catch (Throwable denied) {
                return denied.getClass().getSimpleName();
            }
        }
        record(context, "probe=ok");
        return "ok";
    }

    /** Compact state for the desktop: live port, failure streak and the last attempt. */
    static String status(Context context) {
        SharedPreferences preferences = preferences(context);
        int failures = preferences.getInt(FAILURES, 0);
        StringBuilder text = new StringBuilder();
        text.append("adbd=").append(listening() ? "up" : "down");
        text.append(" fail=").append(failures);
        if (failures > 0) {
            long since = preferences.getLong(SINCE, 0);
            if (since > 0) text.append(" since=").append(age(since));
        }
        long bootAt = preferences.getLong(BOOT_AT, 0);
        if (bootAt > 0) {
            text.append(" boot=").append(age(bootAt)).append('/').append(preferences.getString(BOOT_ACTION, "?"));
            text.append('#').append(preferences.getInt(BOOT_COUNT, 0));
        }
        long restoreAt = preferences.getLong(RESTORE_AT, 0);
        if (restoreAt > 0) text.append(" restore=").append(age(restoreAt)).append('#').append(preferences.getInt(RESTORE_COUNT, 0));
        text.append(" last=").append(preferences.getString(LAST, "never"));
        return text.toString();
    }

    /**
     * Records that a boot broadcast actually reached this package.
     *
     * 这一条是区分“保活真的生效”和“看起来生效”的唯一证据：固件 force-stop 之后包会进入 stopped，
     * 而 stopped 的包收不到隐式广播，所以只要这里留下了记录，就说明关机时没有被停掉。
     */
    static void markBoot(Context context, String action) {
        Context app = context.getApplicationContext();
        if (app == null) return;
        String label = "boot " + shortAction(action);
        SharedPreferences preferences = preferences(app);
        synchronized (AdbKeepAlive.class) {
            SharedPreferences.Editor editor = preferences.edit();
            editor.putLong(BOOT_AT, System.currentTimeMillis());
            editor.putString(BOOT_ACTION, shortAction(action));
            editor.putInt(BOOT_COUNT, preferences.getInt(BOOT_COUNT, 0) + 1);
            editor.putString(HISTORY, push(preferences.getString(HISTORY, ""), timestamp() + " " + label));
            editor.apply();
        }
    }

    /** 只保留 action 的最后一段，完整名字太长，历史里放不下。 */
    private static String shortAction(String action) {
        if (action == null || action.isEmpty()) return "?";
        int dot = action.lastIndexOf('.');
        return dot < 0 ? action : action.substring(dot + 1);
    }

    private static String timestamp() {
        return new SimpleDateFormat("HH:mm:ss", Locale.US).format(new Date());
    }

    /** The most recent passes, oldest first, separated by a pipe. */
    static String history(Context context) {
        return preferences(context).getString(HISTORY, "");
    }

    /** True unless the desktop turned the guardian off. */
    static boolean enabled(Context context) {
        return preferences(context).getBoolean(ENABLED, true);
    }

    /** Gap between passes once the daemon is up, clamped so a typo cannot spin the chain. */
    static long interval(Context context) {
        int seconds = preferences(context).getInt(INTERVAL, DEFAULT_INTERVAL);
        return Math.max(MIN_INTERVAL, Math.min(MAX_INTERVAL, seconds)) * 1000L;
    }

    static long nextDelay(Context context, String result) {
        long configured = interval(context);
        if (result.contains("adbd=up") || "busy".equals(result)) return configured;
        if (result.contains("SecurityException")) return Math.max(configured, 900_000L);
        long minimum = "offline".equals(result) ? Math.max(configured, 60_000L) : configured;
        int failures = preferences(context).getInt(FAILURES, 0);
        int exponent = Math.max(0, Math.min(4, failures - 1));
        return Math.min(minimum << exponent, Math.max(300_000L, configured));
    }

    /** Applies one setting, "enabled=0" or "interval=120", then reports the whole configuration. */
    static String configure(Context context, String key) {
        String text = key == null ? "" : key.trim();
        int split = text.indexOf('=');
        if (split > 0) {
            String name = text.substring(0, split).trim();
            String value = text.substring(split + 1).trim();
            SharedPreferences.Editor editor = preferences(context).edit();
            if (ENABLED.equals(name)) {
                editor.putBoolean(ENABLED, !"0".equals(value) && !"false".equalsIgnoreCase(value));
                editor.apply();
            } else if (INTERVAL.equals(name)) {
                try {
                    editor.putInt(INTERVAL, Integer.parseInt(value));
                    editor.apply();
                } catch (NumberFormatException ignored) {
                    // Keep the previous value rather than guessing.
                }
            }
        }
        return configuration(context);
    }

    static String configuration(Context context) {
        return "enabled=" + (enabled(context) ? "1" : "0") + " interval=" + (interval(context) / 1000);
    }

    /**
     * The transition the system watches for. Each switch is written to zero and back, which is what
     * the settings screen does when someone flips the toggle.
     */
    private static String flip(Context context, BooleanSupplier cancelled) {
        ContentResolver resolver = context.getContentResolver();
        for (String key : SWITCHES) {
            // Complete an in-progress setting transition before respecting cancellation.
            if (cancelled.getAsBoolean()) return "stopped";
            try {
                Settings.Global.putInt(resolver, key, 0);
                pause(350);
                Settings.Global.putInt(resolver, key, 1);
                pause(350);
                if (Settings.Global.getInt(resolver, key, -1) != 1) return key + "=unconfirmed";
            } catch (Throwable denied) {
                return denied.getClass().getSimpleName();
            }
        }
        return "ok";
    }

    /** AdbService refuses to start adbd when no network is up, so the switches would be wasted. */
    private static boolean online(Context context) {
        try {
            ConnectivityManager manager = (ConnectivityManager) context.getSystemService(Context.CONNECTIVITY_SERVICE);
            if (manager == null) return false;
            NetworkInfo network = manager.getActiveNetworkInfo();
            return network != null && network.isConnected();
        } catch (Throwable unknown) {
            // Wait for a confirmed network before attempting a settings transition.
            return false;
        }
    }

    private static void record(Context context, String result) {
        Context app = context.getApplicationContext();
        SharedPreferences preferences = preferences(app);
        boolean working = result.contains("adbd=up");
        String line = new SimpleDateFormat("HH:mm:ss", Locale.US).format(new Date()) + " " + result;
        synchronized (AdbKeepAlive.class) {
            // 服务循环和兜底任务都可能走到这里，同一次健康状态不必记两行。
            long now = System.currentTimeMillis();
            if (result.equals(preferences.getString(LAST, "")) &&
                    now - preferences.getLong(LAST_AT, 0) < 55_000L) return;
            SharedPreferences.Editor editor = preferences.edit();
            editor.putString(LAST, result);
            editor.putLong(LAST_AT, now);
            editor.putString(HISTORY, push(preferences.getString(HISTORY, ""), line));
            if (working) {
                editor.putInt(FAILURES, 0);
                editor.remove(SINCE);
                // 恢复成功单独记一笔：历史只留最近 20 条，翻两天就看不到自愈有没有跑过了。
                if (result.contains("switches=ok")) {
                    editor.putLong(RESTORE_AT, now);
                    editor.putInt(RESTORE_COUNT, preferences.getInt(RESTORE_COUNT, 0) + 1);
                }
            } else if (!result.startsWith("probe=")) {
                int failures = preferences.getInt(FAILURES, 0) + 1;
                editor.putInt(FAILURES, failures);
                if (failures == 1) editor.putLong(SINCE, System.currentTimeMillis());
            }
            editor.apply();
        }
    }

    private static String push(String history, String line) {
        String[] lines = history.isEmpty() ? new String[0] : history.split("\\|");
        StringBuilder text = new StringBuilder();
        for (int i = Math.max(0, lines.length - (HISTORY_LIMIT - 1)); i < lines.length; i++) {
            if (text.length() > 0) text.append('|');
            text.append(lines[i]);
        }
        if (text.length() > 0) text.append('|');
        text.append(line);
        return text.toString();
    }

    private static String age(long since) {
        long seconds = Math.max(0, (System.currentTimeMillis() - since) / 1000);
        if (seconds < 60) return seconds + "s";
        if (seconds < 3600) return (seconds / 60) + "m";
        return (seconds / 3600) + "h";
    }

    private static SharedPreferences preferences(Context context) {
        return context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE);
    }

    private static boolean waitFor(long millis, BooleanSupplier cancelled) {
        long deadline = android.os.SystemClock.elapsedRealtime() + millis;
        while (android.os.SystemClock.elapsedRealtime() < deadline) {
            if (cancelled.getAsBoolean() || Thread.currentThread().isInterrupted()) return false;
            if (listening()) return true;
            pause(500);
        }
        return listening();
    }

    private static void pause(long millis) {
        try { Thread.sleep(millis); } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        }
    }

}
