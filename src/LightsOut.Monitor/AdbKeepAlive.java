package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.content.SharedPreferences;
import android.net.ConnectivityManager;
import android.net.NetworkInfo;
import android.os.IBinder;
import android.os.Parcel;
import android.provider.Settings;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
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
    private static final String TV_SERVICE = "TvService";
    private static final String TV_INTERFACE = "mitv.internal.ITvService";
    private static final int TV_EXECUTE = 3;
    private static final String PREFERENCES = "guardian";
    private static final String LAST = "last";
    private static final String FAILURES = "failures";
    private static final String SINCE = "since";
    private static final String HISTORY = "history";
    private static final String ENABLED = "enabled";
    private static final String INTERVAL = "interval";
    private static final int HISTORY_LIMIT = 10;
    /** Default gap between passes once the daemon is up; also what a restart waits for. */
    static final int DEFAULT_INTERVAL = 120;
    static final int MIN_INTERVAL = 30;
    static final int MAX_INTERVAL = 3600;

    private static final String[] SWITCHES = {
        "development_settings_enabled",
        "adb_enabled",
        "adb_wifi_enabled"
    };

    private static final String[] COMMANDS = {
        "settings put global development_settings_enabled 1",
        "settings put global adb_enabled 1",
        "settings put global adb_wifi_enabled 1",
        "setprop service.adb.tcp.port 5555",
        "setprop persist.adb.tcp.port 5555",
        "setprop persist.appcontrol_w_mask -134250497",
        "setprop ctl.restart adbd"
    };

    private AdbKeepAlive() { }

    /** True when something already listens on the ADB port, which means adbd is running. */
    static boolean listening() {
        try (ServerSocket probe = new ServerSocket()) {
            probe.setReuseAddress(true);
            probe.bind(new InetSocketAddress("127.0.0.1", PORT));
            return false;
        } catch (IOException occupied) {
            return true;
        } catch (RuntimeException denied) {
            // Cannot probe without the socket permission; assume it is fine rather than restart
            // the daemon on every check.
            return true;
        }
    }

    /**
     * One scheduled pass. A listening port means there is nothing to do; otherwise the daemon is
     * restored and the outcome is recorded either way.
     */
    private static final AtomicBoolean checking = new AtomicBoolean();

    static String check(Context context) {
        return check(context, () -> false);
    }

    static String check(Context context, BooleanSupplier cancelled) {
        if (!checking.compareAndSet(false, true)) return "busy";
        try { return checkOnce(context, cancelled); }
        finally { checking.set(false); }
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
     * then waits for the port. The service route is a last resort: it only works for callers the
     * display trusts, so its answer is recorded rather than relied upon.
     */
    private static String restore(Context context, BooleanSupplier cancelled) {
        String switches = flip(context, cancelled);
        boolean up = waitFor(4000, cancelled);
        if (cancelled.getAsBoolean()) return "stopped";
        String service = up ? "skipped" : execute(join(COMMANDS));
        if (!up) up = waitFor(6000, cancelled);
        return "switches=" + switches + " tvservice=" + service + " adbd=" + (up ? "up" : "down");
    }

    /** Applies the switches without the transition, to check the grant without touching adbd. */
    static String probe(Context context) {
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
        text.append(" last=").append(preferences.getString(LAST, "never"));
        return text.toString();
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
        if ("offline".equals(result)) return Math.max(configured, 60_000L);
        int failures = preferences(context).getInt(FAILURES, 0);
        int exponent = Math.max(0, Math.min(5, failures - 1));
        return Math.min(GuardianJobService.RETRY << exponent, Math.max(300_000L, configured));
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
            if (manager == null) return true;
            NetworkInfo network = manager.getActiveNetworkInfo();
            return network != null && network.isConnected();
        } catch (Throwable unknown) {
            // Cannot tell, so try rather than skip: a failed pass is recorded and retried anyway.
            return true;
        }
    }

    private static void record(Context context, String result) {
        Context app = context.getApplicationContext();
        SharedPreferences preferences = preferences(app);
        boolean working = result.contains("adbd=up");
        String line = new SimpleDateFormat("HH:mm:ss", Locale.US).format(new Date()) + " " + result;
        synchronized (AdbKeepAlive.class) {
            SharedPreferences.Editor editor = preferences.edit();
            editor.putString(LAST, result);
            editor.putString(HISTORY, push(preferences.getString(HISTORY, ""), line));
            if (working) {
                editor.putInt(FAILURES, 0);
                editor.remove(SINCE);
            } else {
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

    private static String join(String[] commands) {
        StringBuilder text = new StringBuilder();
        for (String command : commands) {
            if (text.length() > 0) text.append(';');
            text.append(command);
        }
        return text.toString();
    }

    private static String execute(String command) {
        IBinder binder;
        try {
            // ServiceManager is hidden from the public SDK, so it is reached by name.
            binder = (IBinder) Class.forName("android.os.ServiceManager")
                    .getMethod("getService", String.class).invoke(null, TV_SERVICE);
        } catch (Throwable hidden) {
            return "no_service_manager";
        }
        if (binder == null) return "no_tvservice";
        Parcel data = Parcel.obtain();
        Parcel reply = Parcel.obtain();
        try {
            data.writeInterfaceToken(TV_INTERFACE);
            // TvService splits its argument on whitespace, so the shell sees ${IFS} instead.
            data.writeString(command.replace(" ", "${IFS}"));
            binder.transact(TV_EXECUTE, data, reply, 0);
            reply.readException();
            return "ok";
        } catch (Throwable failure) {
            return failure.getClass().getSimpleName();
        } finally {
            reply.recycle();
            data.recycle();
        }
    }
}
