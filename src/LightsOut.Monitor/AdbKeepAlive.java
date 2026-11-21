package lightsout.monitor;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.IBinder;
import android.os.Parcel;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.ServerSocket;

/**
 * Keeps wireless ADB reachable after the display restarts.
 *
 * An ordinary application cannot change these properties itself, so the command is handed to
 * TvService, which runs it with the display's own system identity — the same channel the
 * desktop tool uses. The command mirrors what the television's developer options write.
 */
final class AdbKeepAlive {
    static final int PORT = 5555;
    private static final String TV_SERVICE = "TvService";
    private static final String TV_INTERFACE = "mitv.internal.ITvService";
    private static final int TV_EXECUTE = 3;
    private static final String PREFERENCES = "guardian";
    private static final String LAST_RESULT = "last";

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

    /** Re-applies the wireless ADB state and records what happened. */
    static String restore(Context context) {
        String result = execute(join(COMMANDS));
        remember(context, result);
        return result;
    }

    static String status(Context context) {
        SharedPreferences preferences = context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE);
        String last = preferences.getString(LAST_RESULT, "never");
        return "adbd=" + (listening() ? "up" : "down") + " last=" + last;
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
