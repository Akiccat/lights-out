import lightsout.runtime.ProcessDeadline;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

/**
 * Switches the television's audio output.
 *
 * Changing the stored setting alone does not move the audio path, so this tool performs the
 * same three steps the television does: ask AudioService for the route, retarget the Android
 * output device, then tell TvService to save and announce the new device.
 *
 *   get <result>
 *   set <0 speaker | 3 arc | 5 headphone | 8 hdmi-eArc> <result>
 */
public final class SoundTool {
    private static final int SPEAKER = 0, ARC = 3, HEADPHONE = 5, HDMI = 8;
    private static final int STREAM_MUSIC = 3;
    // Output device bits from the native audio device mask (not AudioDeviceInfo types).
    private static final int OUT_SPEAKER = 0x2, OUT_WIRED = 0x4 | 0x8;
    private static final int OUT_HDMI = 0x400 | 0x4000000 | 0x8000000;

    private static Method audioGetParameters;
    private static Method audioSetParameters;
    private static Method audioOutputName;
    private static Method audioDevicesForStream;
    private static Class<?> audioServiceType;
    private static Object audioService;

    public static void main(String[] args) {
        String output = args.length > 0 ? args[args.length - 1] : "/sdcard/lightsout-sound.txt";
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
            if ("get".equals(args[0])) {
                load();
                return summary();
            }
            if (!"set".equals(args[0])) {
                return "error=unknown_command";
            }
            int device = Integer.parseInt(args[1]);
            if (device != SPEAKER && device != ARC && device != HEADPHONE && device != HDMI) {
                return "error=range";
            }
            load();
            int before = field(summary(), "device");
            apply(device);
            String state = summary();
            int reported = field(state, "device");
            // The route moves asynchronously, so give AudioFlinger a moment before reverting.
            for (int attempt = 0; attempt < 6 && !matches(device, reported); attempt++) {
                pause(200);
                state = summary();
                reported = field(state, "device");
            }
            boolean confirmed = matches(device, reported);
            if (!confirmed && before >= 0 && before != device) {
                // The route was already moved, so put it back: leaving it pointed at an output
                // with nothing plugged in silences the television.
                apply(before);
                return state + " confirmed=0 reverted=" + before;
            }
            return state + " confirmed=" + (confirmed ? 1 : 0);
        } catch (Throwable failure) {
            return "error=" + describe(failure);
        }
    }

    private static void apply(int device) throws Exception {
        int androidDevice = device == SPEAKER ? 2 : device == HEADPHONE ? 4 : 262144;
        int forceConfig = device == SPEAKER ? 1 : device == HEADPHONE ? 2 : 16;
        boolean hdmiArc = device == ARC || device == HDMI;

        String spdif = (String) audioGetParameters.invoke(null, "xmfeaspdifdet");
        boolean spdifSupported = "xmfeaspdifdet=support".equals(spdif);
        audioSetParameters.invoke(null, "xiaomi_switch_device=true");
        try {
            setForceUse(forceConfig);
            audioServiceType.getMethod("setHdmiSystemAudioSupported", boolean.class).invoke(audioService, hdmiArc);
            if (!spdifSupported) disconnectSpdif();
            String name = (String) audioOutputName.invoke(null, androidDevice);
            audioSetParameters.invoke(null, "switch_output_device=" + name);
        } finally {
            try { audioSetParameters.invoke(null, "xiaomi_switch_device=false"); } catch (Throwable ignored) { }
        }
        // TvService keeps the user's choice so the television restores it on its own.
        TvService.invoke(32, device, false);
        TvService.invoke(33, device, false);
    }

    private static void setForceUse(int config) throws Exception {
        try {
            audioServiceType.getMethod("xmSetForceUse", int.class, int.class).invoke(audioService, 1, config);
        } catch (Throwable stale) {
            audioService = null;
            loadAudioService(true);
            audioServiceType.getMethod("xmSetForceUse", int.class, int.class).invoke(audioService, 1, config);
        }
    }

    /**
     * Releases the optical output when the firmware reports no SPDIF support. Without this the
     * audio path can stay attached to a port that does not exist.
     */
    private static void disconnectSpdif() {
        try {
            Class<?> attributes = Class.forName("android.media.AudioDeviceAttributes");
            Class<?> service = Class.forName("android.media.IAudioService");
            Object value = attributes.getConstructor(int.class, int.class, String.class)
                    .newInstance(2, 524288, "");
            service.getMethod("setWiredDeviceConnectionState", attributes, int.class, String.class)
                    .invoke(audioService, value, 0, "mitv.service");
            return;
        } catch (Throwable unsupported) {
            try {
                audioServiceType.getMethod("setWiredDeviceConnectionState", int.class, int.class, String.class, String.class)
                        .invoke(audioService, 524288, 0, "", "Spdif");
            } catch (Throwable ignored) {
                // Firmware keeps the port disconnected on its own.
            }
        }
    }

    private static boolean matches(int requested, int reported) {
        return reported == requested || (requested == ARC && reported == HDMI) || (requested == HDMI && reported == ARC);
    }

    /**
     * What the music stream is actually connected to. The stored value in TvService only follows
     * changes made through the television menu, so a jack plugged in by hand never reaches it and
     * reading that value alone reports the speakers while the sound is already on headphones.
     */
    private static int routedDevice() {
        if (audioDevicesForStream == null) return -1;
        try {
            int mask = (Integer) audioDevicesForStream.invoke(null, STREAM_MUSIC);
            if ((mask & OUT_WIRED) != 0) return HEADPHONE;
            if ((mask & OUT_HDMI) != 0) return HDMI;
            if ((mask & OUT_SPEAKER) != 0) return SPEAKER;
        } catch (Throwable unsupported) {
            // Firmware without the hidden accessor falls back to the forced route.
        }
        return -1;
    }

    private static void pause(long millis) {
        try { Thread.sleep(millis); }
        catch (InterruptedException interrupted) { Thread.currentThread().interrupt(); }
    }

    private static String summary() throws Exception {
        int forceUse = (Integer) audioServiceType.getMethod("xmGetForceUse", int.class).invoke(audioService, 1);
        boolean hdmiAudio = (Boolean) audioServiceType.getMethod("isHdmiSystemAudioSupported").invoke(audioService);
        int routed = routedDevice();
        int stored = TvService.invoke(34, null, true);
        int device;
        if (routed >= 0) device = routed;
        else if (forceUse == 16) device = HDMI;
        else if (forceUse == 2) device = HEADPHONE;
        else if (stored == SPEAKER || stored == ARC || stored == HEADPHONE || stored == HDMI) device = stored;
        else device = SPEAKER;
        String spdif = (String) audioGetParameters.invoke(null, "xmfeaspdifdet");
        return "device=" + device + " forceUse=" + forceUse + " hdmi=" + (hdmiAudio ? 1 : 0)
                + " spdif=" + ("xmfeaspdifdet=support".equals(spdif) ? 1 : 0);
    }

    private static void load() throws Exception {
        Class<?> audioSystem = Class.forName("android.media.AudioSystem");
        audioGetParameters = audioSystem.getMethod("getParameters", String.class);
        audioSetParameters = audioSystem.getMethod("setParameters", String.class);
        audioOutputName = audioSystem.getMethod("getOutputDeviceName", int.class);
        try { audioDevicesForStream = audioSystem.getMethod("getDevicesForStream", int.class); }
        catch (NoSuchMethodException older) { audioDevicesForStream = null; }
        audioServiceType = Class.forName("android.media.IAudioService");
        loadAudioService(false);
        TvService.load();
    }

    private static void loadAudioService(boolean refresh) throws Exception {
        if (audioService != null && !refresh) return;
        Class<?> manager = Class.forName("android.os.ServiceManager");
        Class<?> binder = Class.forName("android.os.IBinder");
        Object token = manager.getMethod("getService", String.class).invoke(null, "audio");
        if (token == null) throw new IllegalStateException("no_audio_service");
        audioService = Class.forName("android.media.IAudioService$Stub")
                .getMethod("asInterface", binder).invoke(null, token);
        if (audioService == null) throw new IllegalStateException("no_audio_interface");
    }

    private static int field(String summary, String key) {
        for (String token : summary.split(" ")) {
            int equals = token.indexOf('=');
            if (equals > 0 && token.substring(0, equals).equals(key))
                try { return Integer.parseInt(token.substring(equals + 1)); } catch (NumberFormatException invalid) { return -1; }
        }
        return -1;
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

    /** Binder transactions to TvService, which stores and announces the chosen device. */
    private static final class TvService {
        private static Method getService, obtain, writeToken, writeInt, readException, readInt, recycle, transact;

        static void load() throws Exception {
            if (transact != null) return;
            Class<?> manager = Class.forName("android.os.ServiceManager");
            getService = manager.getMethod("getService", String.class);
            Class<?> binder = Class.forName("android.os.IBinder");
            Class<?> parcel = Class.forName("android.os.Parcel");
            obtain = parcel.getMethod("obtain");
            writeToken = parcel.getMethod("writeInterfaceToken", String.class);
            writeInt = parcel.getMethod("writeInt", int.class);
            readException = parcel.getMethod("readException");
            readInt = parcel.getMethod("readInt");
            recycle = parcel.getMethod("recycle");
            transact = binder.getMethod("transact", int.class, parcel, parcel, int.class);
        }

        static int invoke(int code, Integer argument, boolean readResult) throws Exception {
            Object binder = getService.invoke(null, "TvService");
            if (binder == null) return -1;
            Object data = obtain.invoke(null);
            Object reply = obtain.invoke(null);
            try {
                writeToken.invoke(data, "mitv.internal.ITvService");
                if (argument != null) writeInt.invoke(data, argument.intValue());
                boolean accepted = (Boolean) transact.invoke(binder, code, data, reply, 0);
                readException.invoke(reply);
                return readResult ? (Integer) readInt.invoke(reply) : (accepted ? 1 : 0);
            } finally {
                try { recycle.invoke(reply); } catch (Throwable ignored) { }
                try { recycle.invoke(data); } catch (Throwable ignored) { }
            }
        }
    }
}
