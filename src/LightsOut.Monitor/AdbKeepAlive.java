package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.content.SharedPreferences;
import android.os.IBinder;
import android.os.Parcel;
import android.provider.Settings;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.ServerSocket;

/**
 * Keeps wireless ADB reachable after the display restarts.
 *
 * The developer switches are ordinary settings, so the companion can write them once it holds
 * WRITE_SECURE_SETTINGS. What matters is that adbd only reacts to a change: writing the value it
 * already holds leaves the daemon stopped. Each switch is therefore taken to zero and back, which
 * is the same transition the settings screen performs when the toggle is flipped.
 *
 * The service route is kept as a last resort. It only works for callers the display trusts, so it
 * is attempted after the switches and its answer is recorded rather than relied on.
 */
final class AdbKeepAlive {
    static final int PORT = 5555;
    private static final String TV_SERVICE = "TvService";
    private static final String TV_INTERFACE = "mitv.internal.ITvService";
    private static final int TV_EXECUTE = 3;
    private static final String PREFERENCES = "guardian";
    private static final String LAST_RESULT = "last";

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
     * A restart always leaves adbd without its network port, so the boot path restores without
     * asking: there is nothing listening to preserve, and a check here could only skip the work.
     */
    static String restore(Context context) {
        String switches = flip(context);
        boolean up = waitFor(4000);
        // Only ask the service when the switches did not do the job.
        String service = up ? "skipped" : execute(join(COMMANDS));
        if (!up) up = waitFor(6000);
        String result = "switches=" + switches + " tvservice=" + service + " adbd=" + (up ? "up" : "down");
        remember(context, result);
        return result;
    }

    /** Periodic path: leaves a working daemon alone and only restores when the port is free. */
    static void ensure(Context context) {
        if (!listening()) restore(context);
    }

    /**
     * Takes each switch to zero and back, so the system sees the same transition as a user toggle.
     * The stored value ends where it started.
     */
    private static String flip(Context context) {
        ContentResolver resolver = context.getContentResolver();
        for (String key : SWITCHES) {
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
        remember(context, "probe=ok");
        return "ok";
    }

    static String status(Context context) {
        SharedPreferences preferences = context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE);
        String last = preferences.getString(LAST_RESULT, "never");
        return "adbd=" + (listening() ? "up" : "down") + " last=" + last;
    }

    private static boolean waitFor(long millis) {
        long deadline = System.currentTimeMillis() + millis;
        while (System.currentTimeMillis() < deadline) {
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

    private static void remember(Context context, String result) {
        context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)
                .edit().putString(LAST_RESULT, result).apply();
    }
}
