import lightsout.runtime.ProcessDeadline;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

/**
 * Minimal picture bridge for the MediaTek panel APIs that a plain application cannot load.
 *
 *   get <key> <result>
 *       Reads one native panel value.
 *
 *   set <key> <value> <result>
 *       Writes one native panel value. The caller keeps the stored settings in step and
 *       refreshes the picture engine, exactly like the television's own menu does.
 *
 *   colorGains <red> <green> <blue> <result>
 *       Commits all three white-balance channels in one call. Writing the three stored keys
 *       one by one lets the firmware restore the untouched channels to 1024.
 *
 *   ramp <key> <from> <to> <step> <stepMillis> <result>
 *       Steps a native value towards the target. A single large jump makes the panel overshoot
 *       or flash, which is why the television's own brightness key walks in small steps.
 */
public final class PictureTool {
    private static final int READ_TIMEOUT_MILLIS = 2500;
    private static final String CONFIG_JAR = "/system/framework/mitvmiddlewareimpl.jar";
    private static final String CONFIG_APK = "/system_ext/priv-app/TvServices/TvServices.apk";
    private static final String NATIVE_LIBS = "/vendor/lib64:/system/lib64:/system_ext/lib64";

    private static Method configGet;
    private static Method configSet;
    private static Object display;
    private static Object userTemperature;
    private static Constructor<?> colorData;
    private static Method writeGains;

    static final class ReadTimeout extends Exception {
        final String reply;

        ReadTimeout(String reply) {
            super("Panel read timed out");
            this.reply = reply;
        }
    }

    public static void main(String[] args) {
        String output = args.length > 0 ? args[args.length - 1] : "/sdcard/lightsout-picture.txt";
        try {
            if (args.length >= 3 && "daemon".equals(args[0])) {
                PanelDaemon.serve(number(args, 1, PanelDaemon.Port), output);
                return;
            }
            if (args.length < 2) {
                PanelIo.finish(output, "error=usage");
                return;
            }
            // The last argument is the result file; the command itself does not need it.
            try (ProcessDeadline deadline = ProcessDeadline.start(10)) {
                try {
                    PanelIo.finish(output, execute(java.util.Arrays.copyOf(args, args.length - 1)));
                } catch (ReadTimeout timeout) {
                    try { PanelIo.write(output, timeout.reply); }
                    finally { ProcessDeadline.killOwnProcess(); }
                }
            }
        } catch (Throwable failure) {
            PanelIo.finish(output, "error=" + describe(failure));
        }
    }

    /** Runs one command and returns its key/value result. Shared with the resident daemon. */
    static String execute(String[] args) throws ReadTimeout {
        try {
            if ("ping".equals(args[0])) return "pong=1";
            if ("get".equals(args[0])) {
                loadConfig();
                String value = readBack(args[1], "error=timeout");
                return "?".equals(value) ? "error=timeout" : "value=" + value;
            }
            if ("set".equals(args[0])) {
                loadConfig();
                int value = number(args, 2, -1);
                // Some switches are written with their own update flag; the menu uses 3 for most
                // values and 1 for the ambient light switch.
                int update = args.length >= 4 ? number(args, 3, 3) : 3;
                int status = (Integer) configSet.invoke(null, -1, args[1], value, update);
                String statusField = " status=" + status;
                return "applied=" + readBack(args[1], "applied=?" + statusField) + statusField;
            }
            if ("reset".equals(args[0])) {
                loadConfig();
                int status = (Integer) configSet.invoke(null, -1, "g_fusion_picture__pic_reset_def_bypicmode", 0, 3);
                return "status=" + status;
            }
            if ("colorGains".equals(args[0])) {
                loadFactory();
                int red = number(args, 1, 1024), green = number(args, 2, 1024), blue = number(args, 3, 1024);
                Object data = colorData.newInstance(clamp(red, 524, 1524), clamp(green, 524, 1524), clamp(blue, 524, 1524),
                        1024, 1024, 1024);
                int status = (Integer) writeGains.invoke(display, userTemperature, data, 0);
                return "status=" + status + " red=" + red + " green=" + green + " blue=" + blue;
            }
            if ("ramp".equals(args[0])) {
                loadConfig();
                String key = args[1];
                int from = number(args, 2, 0), target = number(args, 3, from);
                int step = Math.max(1, number(args, 4, 1));
                int pause = clamp(number(args, 5, 0), 0, 1000);
                int applied = ramp(key, from, target, step, pause);
                return "applied=" + applied + " target=" + target;
            }
            return "error=unknown_command";
        } catch (ReadTimeout timeout) {
            throw timeout;
        } catch (Throwable failure) {
            return "error=" + describe(failure);
        }
    }

    /// <summary>
    /// The config bridge is all that a read or a single-key write needs. Keeping it separate
    /// from the factory bridge matters: building the factory client installs a handler and a
    /// content observer, which can stall in this bare process and used to take the reads down
    /// with it.
    /// </summary>
    private static void loadConfig() throws Exception {
        if (configGet != null) return;
        ClassLoader loader = vendorLoader();
        Class<?> nativeClass = loader.loadClass("com.mediatek.twoworlds.tv.TVNative");
        configGet = nativeClass.getDeclaredMethod("getConfigValue_native", int.class, String.class);
        configGet.setAccessible(true);
        configSet = nativeClass.getDeclaredMethod("setConfigValue_native", int.class, String.class, int.class, int.class);
        configSet.setAccessible(true);
    }

    private static void loadFactory() throws Exception {
        if (writeGains != null) return;
        ClassLoader loader = vendorLoader();
        Class<?> displayClass = loader.loadClass("com.mediatek.twoworlds.factory.MtkTvFApiDisplay");
        display = displayClass.getMethod("getInstance").invoke(null);
        Class<?> temperatureClass = loader.loadClass(
                "com.mediatek.twoworlds.factory.common.MtkTvFApiDisplayTypes$EnumColorTemperature");
        userTemperature = Enum.valueOf(temperatureClass.asSubclass(Enum.class), "E_MTK_FAPI_COLOR_TEMP_USER");
        Class<?> dataClass = loader.loadClass("com.mediatek.twoworlds.factory.common.MtkTvFApiDisplayTypes$ColorTempData");
        colorData = dataClass.getConstructor(int.class, int.class, int.class, int.class, int.class, int.class);
        writeGains = displayClass.getMethod("setWbGainOffsetEx", temperatureClass, dataClass, int.class);
    }

    private static ClassLoader vendorLoader() throws Exception {
        return PanelLoader.vendor();
    }

    // Only one command runs at a time. If native code misses the deadline, the caller
    // publishes this command's result and terminates this VM with the reader still inside it.
    private static String readBack(String key, String timeoutReply) throws ReadTimeout {
        final String[] holder = new String[1];
        Thread reader = new Thread(() -> {
            try { holder[0] = String.valueOf(configGet.invoke(null, -1, key)); }
            catch (Throwable unreadable) { holder[0] = "?"; }
        }, "lightsout-picture-read");
        reader.setDaemon(true);
        reader.start();
        try { reader.join(READ_TIMEOUT_MILLIS); } catch (InterruptedException interrupted) { Thread.currentThread().interrupt(); }
        if (reader.isAlive()) throw new ReadTimeout(timeoutReply);
        return holder[0] == null ? "?" : holder[0];
    }

    private static int ramp(String key, int from, int target, int stepSize, int stepMillis) throws Exception {        int value = from;
        int step = target >= from ? stepSize : -stepSize;
        while (true) {
            configSet.invoke(null, -1, key, value, 3);
            if (value == target) return value;
            int next = value + step;
            if ((step > 0 && next > target) || (step < 0 && next < target)) next = target;
            value = next;
            if (stepMillis > 0) Thread.sleep(stepMillis);
        }
    }

    private static int number(String[] args, int index, int fallback) {
        if (index >= args.length) return fallback;
        try { return Integer.parseInt(args[index]); } catch (NumberFormatException invalid) { return fallback; }
    }

    private static int clamp(int value, int low, int high) {
        return Math.max(low, Math.min(high, value));
    }

    private static String describe(Throwable failure) {
        Throwable cause = failure.getCause() == null ? failure : failure.getCause();
        String message = cause.getMessage();
        return cause.getClass().getSimpleName() + (message == null ? "" : ":" + message.replace('\n', ' '));
    }

    private static void write(String path, String text) {
        File file = new File(path);
        File parent = file.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        try (BufferedWriter writer = new BufferedWriter(
                new OutputStreamWriter(new FileOutputStream(file), StandardCharsets.UTF_8))) {
            writer.write(text);
            writer.flush();
        } catch (Exception ignored) {
            // The caller reports a missing result.
        }
    }
}
