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
    private static final String CONFIG_JAR = "/system/framework/mitvmiddlewareimpl.jar";
    private static final String CONFIG_APK = "/system_ext/priv-app/TvServices/TvServices.apk";
    private static final String NATIVE_LIBS = "/vendor/lib64:/system/lib64:/system_ext/lib64";

    private static Method configGet;
    private static Method configSet;
    private static Object display;
    private static Object userTemperature;
    private static Constructor<?> colorData;
    private static Method writeGains;

    public static void main(String[] args) {
        String output = args.length > 0 ? args[args.length - 1] : "/sdcard/lightsout-picture.txt";
        try {
            if (args.length < 2) {
                write(output, "error=usage");
                return;
            }
            load();
            if ("get".equals(args[0])) {
                write(output, "value=" + configGet.invoke(null, -1, args[1]));
                return;
            }
            if ("set".equals(args[0])) {
                int value = number(args, 2, -1);
                int status = (Integer) configSet.invoke(null, -1, args[1], value, 3);
                String applied;
                try { applied = String.valueOf(configGet.invoke(null, -1, args[1])); }
                catch (Throwable unreadable) { applied = "?"; }
                write(output, "applied=" + applied + " status=" + status);
                return;
            }
            if ("colorGains".equals(args[0])) {
                int red = number(args, 1, 1024), green = number(args, 2, 1024), blue = number(args, 3, 1024);
                Object data = colorData.newInstance(clamp(red, 524, 1524), clamp(green, 524, 1524), clamp(blue, 524, 1524),
                        1024, 1024, 1024);
                int status = (Integer) writeGains.invoke(display, userTemperature, data, 0);
                write(output, "status=" + status + " red=" + red + " green=" + green + " blue=" + blue);
                return;
            }
            if ("ramp".equals(args[0])) {
                String key = args[1];
                int from = number(args, 2, 0), target = number(args, 3, from);
                int step = Math.max(1, number(args, 4, 1));
                int pause = clamp(number(args, 5, 0), 0, 1000);
                int applied = ramp(key, from, target, step, pause);
                write(output, "applied=" + applied + " target=" + target);
                return;
            }
            write(output, "error=unknown_command");
        } catch (Throwable failure) {
            write(output, "error=" + describe(failure));
        }
    }

    private static void load() throws Exception {
        Constructor<?> constructor = Class.forName("dalvik.system.PathClassLoader")
                .getConstructor(String.class, String.class, ClassLoader.class);
        ClassLoader loader = (ClassLoader) constructor.newInstance(
                CONFIG_JAR + ":" + CONFIG_APK, NATIVE_LIBS, ClassLoader.getSystemClassLoader());

        Class<?> nativeClass = loader.loadClass("com.mediatek.twoworlds.tv.TVNative");
        configGet = nativeClass.getDeclaredMethod("getConfigValue_native", int.class, String.class);
        configGet.setAccessible(true);
        configSet = nativeClass.getDeclaredMethod("setConfigValue_native", int.class, String.class, int.class, int.class);
        configSet.setAccessible(true);

        Class<?> displayClass = loader.loadClass("com.mediatek.twoworlds.factory.MtkTvFApiDisplay");
        display = displayClass.getMethod("getInstance").invoke(null);
        Class<?> temperatureClass = loader.loadClass(
                "com.mediatek.twoworlds.factory.common.MtkTvFApiDisplayTypes$EnumColorTemperature");
        userTemperature = Enum.valueOf(temperatureClass.asSubclass(Enum.class), "E_MTK_FAPI_COLOR_TEMP_USER");
        Class<?> dataClass = loader.loadClass("com.mediatek.twoworlds.factory.common.MtkTvFApiDisplayTypes$ColorTempData");
        colorData = dataClass.getConstructor(int.class, int.class, int.class, int.class, int.class, int.class);
        writeGains = displayClass.getMethod("setWbGainOffsetEx", temperatureClass, dataClass, int.class);
    }

    private static int ramp(String key, int from, int target, int stepSize, int stepMillis) throws Exception {
        int value = from;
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
        if (index >= args.length - 1) return fallback;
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
