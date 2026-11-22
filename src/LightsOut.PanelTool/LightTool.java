import lightsout.runtime.ProcessDeadline;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

/**
 * Minimal screen-light bridge for Xiaomi televisions with a PM2 light strip.
 *
 * Saving the atmosphere-light settings only records the user's choice; the panel keeps
 * whatever it was showing until the vendor light interface is called. That interface is a
 * HIDL service, so this tool talks to it through HwBinder instead of the settings database.
 *
 * The commands mirror the television's own light modes and accept no raw mode numbers:
 *   off <result>
 *   ambient <result>                        screen-sync
 *   cycle <result>
 *   lighting <illumination 0-14> <temperature 0-2> <result>
 *   solid <illumination 0-14> <colour 0-4> <result>
 */
public final class LightTool {
    private static final String BSP_IFACE = "vendor.mi.hardware.bspmserver@2.0::IBspMServer";
    private static final String CONFIG_IFACE = "vendor.mi.hardware.bspmserver@2.0::IVendorConfig";

    private static Method writeInterfaceToken;
    private static Method writeInt32;
    private static Method verifySuccess;
    private static Method releaseTemporaryStorage;
    private static Method readInt32;
    private static Method readStrongBinder;
    private static Method release;
    private static Method transact;
    private static java.lang.reflect.Constructor<?> parcel;

    public static void main(String[] args) {
        String output = args.length > 0 ? args[args.length - 1] : "/sdcard/lightsout-light.txt";
        try (ProcessDeadline deadline = ProcessDeadline.start(10)) {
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
            int[] pair = resolve(args);
            int result = setLed(pair[0], pair[1]);
            return "mode=" + pair[0] + " color=" + pair[1] + " result=" + result;
        } catch (Throwable failure) {
            return "error=" + describe(failure);
        }
    }

    private static int[] resolve(String[] args) {
        String action = args[0];
        if ("off".equals(action)) return new int[] { 0, 1 };
        if ("ambient".equals(action)) return new int[] { 12, 1 };
        if ("cycle".equals(action)) return new int[] { 3, 1 };
        if ("lighting".equals(action)) {
            int illumination = clamp(number(args, 1, 9), 0, 14);
            int temperature = clamp(number(args, 2, 1), 0, 2);
            int base = temperature == 1 ? 13 : temperature == 0 ? 28 : 43;
            return new int[] { 11, base + illumination };
        }
        if ("solid".equals(action)) {
            int illumination = clamp(number(args, 1, 9), 0, 14);
            int colour = clamp(number(args, 2, 0), 0, 4);
            int[] base = { 58, 73, 103, 88, 118 };
            return new int[] { 1, base[colour] + illumination };
        }
        throw new IllegalArgumentException("unknown action");
    }

    /** Returns the value the light controller reported; 0 means it accepted the action. */
    private static int setLed(int mode, int color) throws Exception {
        load();
        Object config = configBinder();
        Object request = parcel.newInstance();
        Object reply = parcel.newInstance();
        try {
            writeInterfaceToken.invoke(request, CONFIG_IFACE);
            writeInt32.invoke(request, mode);
            writeInt32.invoke(request, color);
            transact.invoke(config, 2, request, reply, 0);
            verifySuccess.invoke(reply);
            releaseTemporaryStorage.invoke(request);
            return (Integer) readInt32.invoke(reply);
        } finally {
            releaseQuietly(reply);
            releaseQuietly(request);
        }
    }

    private static Object configBinder() throws Exception {
        Object bsp = Class.forName("android.os.HwBinder")
                .getMethod("getService", String.class, String.class).invoke(null, BSP_IFACE, "default");
        if (bsp == null) throw new IllegalStateException("no_bsp_service");
        Object request = parcel.newInstance();
        Object reply = parcel.newInstance();
        try {
            writeInterfaceToken.invoke(request, BSP_IFACE);
            transact.invoke(bsp, 6, request, reply, 0);
            verifySuccess.invoke(reply);
            releaseTemporaryStorage.invoke(request);
            int status = (Integer) readInt32.invoke(reply);
            Object config = readStrongBinder.invoke(reply);
            if (status != 0 || config == null) throw new IllegalStateException("no_config_interface");
            return config;
        } finally {
            releaseQuietly(reply);
            releaseQuietly(request);
        }
    }

    private static void load() throws Exception {
        Class<?> binder = Class.forName("android.os.IHwBinder");
        Class<?> hwParcel = Class.forName("android.os.HwParcel");
        parcel = hwParcel.getConstructor();
        writeInterfaceToken = hwParcel.getMethod("writeInterfaceToken", String.class);
        writeInt32 = hwParcel.getMethod("writeInt32", int.class);
        verifySuccess = hwParcel.getMethod("verifySuccess");
        releaseTemporaryStorage = hwParcel.getMethod("releaseTemporaryStorage");
        readInt32 = hwParcel.getMethod("readInt32");
        readStrongBinder = hwParcel.getMethod("readStrongBinder");
        release = hwParcel.getMethod("release");
        transact = binder.getMethod("transact", int.class, hwParcel, hwParcel, int.class);
    }

    private static void releaseQuietly(Object target) {
        if (target == null || release == null) return;
        try { release.invoke(target); } catch (Throwable ignored) { }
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
