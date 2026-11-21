import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

/**
 * Minimal HDR tone-mapping bridge for Xiaomi/MediaTek televisions.
 *
 * The television's own settings app writes the HDR tone mapping through two
 * vendor endpoints that are not reachable from an ordinary application:
 * the MediaTek TV native configuration and Xiaomi's IMiTVProvider attribute.
 * Both live in the vendor class path, so this tool is launched by TvService
 * through app_process with that class path and native library path.
 *
 * Only two commands exist on purpose:
 *   read <result>          report the live configuration and attribute
 *   set  <raw> <result>    write both endpoints and confirm the live value
 * Nothing here accepts a key, a command line, or a shell string.
 */
public final class HdrToneTool {
    private static final String CONFIG_JAR = "/system/framework/mitvmiddlewareimpl.jar";
    private static final String CONFIG_APK = "/system_ext/priv-app/TvServices/TvServices.apk";
    private static final String NATIVE_LIBS = "/vendor/lib64:/system/lib64:/system_ext/lib64";
    private static final String TONE_KEY = "g_video__vid_hdr_tone_mapping_mode";
    private static final int TONE_ATTRIBUTE = 4;
    private static final int NO_ATTRIBUTE = Integer.MIN_VALUE;

    private static Method configGet;
    private static Method configSet;
    private static Method attributeGet;
    private static Method attributeSet;
    private static Object provider;

    public static void main(String[] args) {
        String output = args.length > 0 ? args[args.length - 1] : "/sdcard/lightsout-hdr.txt";
        try {
            if (args.length < 2) {
                PanelIo.finish(output, "error=usage");
                return;
            }
            // The last argument is the result file; the command itself does not need it.
            PanelIo.finish(output, execute(java.util.Arrays.copyOf(args, args.length - 1)));
        } catch (Throwable failure) {
            PanelIo.finish(output, "error=" + describe(failure));
        }
    }

    /** Runs one command and returns its key/value result. Shared with the resident daemon. */
    static String execute(String[] args) {
        try {
            load();
            int before = config();
            if ("read".equals(args[0])) {
                return "config=" + before + " attr=" + attribute();
            }
            if (!"set".equals(args[0])) {
                return "error=unknown_command";
            }
            int target = Integer.parseInt(args[1]);
            if (target < 0 || target > 5) {
                return "error=range";
            }
            if (before != target) {
                int status = configSet(target);
                if (status != 0) {
                    return "error=config_rejected_" + status + " config=" + before + " attr=" + attribute();
                }
            }
            int attrStatus = attributeSet(target);
            int now = config();
            int nowAttribute = attribute();
            if (now != target) {
                // Never leave the configuration and the attribute on different values.
                configSet(before);
                return "error=config_unconfirmed config=" + now + " attr=" + nowAttribute;
            }
            return "config=" + now + " attr=" + nowAttribute + " attrStatus=" + attrStatus;
        } catch (Throwable failure) {
            return "error=" + describe(failure);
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

        Class<?> providerClass = loader.loadClass("xiaomi.hardware.mitv.provider.V1_0.IMiTVProvider");
        attributeGet = providerClass.getMethod("getHdrAttr", int.class);
        attributeSet = providerClass.getMethod("setHdrAttr", int.class, int.class);
        try {
            provider = providerClass.getMethod("getService", boolean.class).invoke(null, false);
        } catch (Throwable unavailable) {
            provider = null;
        }
    }

    private static int config() throws Exception {
        return (Integer) configGet.invoke(null, -1, TONE_KEY);
    }

    /** Returns the native write status; 0 means the panel accepted the value. */
    private static int configSet(int value) throws Exception {
        return (Integer) configSet.invoke(null, -1, TONE_KEY, value, 3);
    }

    private static int attribute() {
        if (provider == null) return -1;
        try {
            return (Integer) attributeGet.invoke(provider, TONE_ATTRIBUTE);
        } catch (Throwable unavailable) {
            return -1;
        }
    }

    private static int attributeSet(int value) {
        if (provider == null) return NO_ATTRIBUTE;
        try {
            return (Integer) attributeSet.invoke(provider, TONE_ATTRIBUTE, value);
        } catch (Throwable unavailable) {
            return NO_ATTRIBUTE;
        }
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
