package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.os.Bundle;
import android.provider.Settings;
import java.lang.reflect.Method;

public final class PanelControl {
    private enum Field {
        dimming("LocalDimming", "picture_local_dimming", 0, 3),
        response("ResponseTime", "picture_response_time", 1, 3),
        gamut("ColorSpace", "tv_picture_advanced_video_color_space", 0, 6),
        sensor("LightSensorStatus", "LightSensor", "tv_picture_light_sensor", 0, 1);

        final String getter, setter, setting;
        final int min, max;

        Field(String name, String setting, int min, int max) {
            this(name, name, setting, min, max);
        }
        Field(String get, String set, String setting, int min, int max) {
            this.getter = "get" + get;
            this.setter = "set" + set;
            this.setting = setting;
            this.min = min;
            this.max = max;
        }

        int read(Object panel, ContentResolver resolver) throws ReflectiveOperationException {
            Method getterMethod = panel.getClass().getMethod(getter);
            if (!implemented(getterMethod) || !implemented(panel.getClass().getMethod(setter, int.class))) return -1;
            int saved = Settings.Global.getInt(resolver, setting, -1);
            if (saved < min || saved > max) return -1;
            int reported = ((Number)getterMethod.invoke(panel)).intValue();
            return reported == saved ? reported : -1;
        }
    }

    private static boolean implemented(Method method) {
        return !method.getDeclaringClass().getSimpleName().endsWith("DefaultImpl");
    }

    private static int current(Object panel, String getter) throws ReflectiveOperationException {
        Method m = panel.getClass().getMethod(getter);
        return implemented(m) ? ((Number)m.invoke(panel)).intValue() : -1;
    }

    private static boolean supports(String feature) throws ReflectiveOperationException {
        Class<?> type = Class.forName("mitv.common.ConfigurationManager");
        Object config = type.getMethod("getInstance").invoke(null);
        return "YES".equals(type.getMethod("queryTvConfigByKey", String.class).invoke(config, feature));
    }

    private static boolean hdrScene(ContentResolver resolver) {
        // The global picture mode contains the MTK ID. These are the HDR scenes offered by the TV menu.
        // 18 在这台固件上是 FreeSync 切过去的游戏模式，桌面端已改走 PanelTool 的精确判定；
        // 这段 APK 侧逻辑暂时保留原样，等能重建 APK 时再同步。
        int mode = Settings.Global.getInt(resolver, "picture_mode", -1);
        return (mode >= 15 && mode <= 19) || (mode >= 25 && mode <= 34) || mode == 76;
    }

    private static final String TONE_CONFIG = "g_video__vid_hdr_tone_mapping_mode";
    private static final int TONE_ATTRIBUTE = 4;

    private static int menuTone(int raw) {
        switch (raw) {
            case 5: return 0; // HGiG
            case 0: return 1; // Detail
            case 2: return 2; // Dynamic
            case 1: return 3; // Bright
            default: return -1;
        }
    }

    private static final class LiveHdr {
        private final Class<?> provider, configType;
        private final Object service, config;

        LiveHdr() throws ReflectiveOperationException {
            provider = Class.forName("xiaomi.hardware.mitv.provider.V1_0.IMiTVProvider");
            service = provider.getMethod("getService", boolean.class).invoke(null, false);
            if (service == null) throw new IllegalStateException("HDR attribute unavailable");
            configType = Class.forName("com.mediatek.twoworlds.tv.MtkTvConfig");
            config = configType.getMethod("getInstance").invoke(null);
        }

        int configValue() throws ReflectiveOperationException {
            return (Integer)configType.getMethod("getConfigValue", String.class).invoke(config, TONE_CONFIG);
        }

        int attribute() throws ReflectiveOperationException {
            return (Integer)provider.getMethod("getHdrAttr", int.class).invoke(service, TONE_ATTRIBUTE);
        }

        void setConfig(int value) throws ReflectiveOperationException {
            int status = (Integer)configType.getMethod("setConfigValue", String.class, int.class, int.class)
                    .invoke(config, TONE_CONFIG, value, 3);
            if (status != 0) throw new IllegalStateException("HDR config write rejected");
        }

        void setAttribute(int value) throws ReflectiveOperationException {
            provider.getMethod("setHdrAttr", int.class, int.class).invoke(service, TONE_ATTRIBUTE, value);
        }

        int currentRaw() throws ReflectiveOperationException {
            int raw = configValue();
            return menuTone(raw) >= 0 && attribute() == raw ? raw : -1;
        }
    }

    private static boolean hdrAvailable(ContentResolver resolver, Bundle result) throws ReflectiveOperationException {
        result.putInt("liveHdrApi", 1);
        if (!supports("support_hdr_tone_mapping")) return false;
        boolean active = hdrScene(resolver);
        result.putInt("hdrActive", active ? 1 : 0);
        return active;
    }

    private static void readHdr(ContentResolver resolver, Bundle result) throws ReflectiveOperationException {
        if (!hdrAvailable(resolver, result)) return;
        // The Xiaomi menu getter reads Settings.Global. A live value requires both hardware endpoints.
        int menu = menuTone(new LiveHdr().currentRaw());
        if (menu < 0) return;
        result.putInt("hdr", menu);
        result.putInt("hgig", "beekeeper".equals(android.os.Build.PRODUCT) ? 1 : 0);
        result.putInt("hdrWritable", 1);
    }

    private static Bundle setHdr(ContentResolver resolver, int target) throws ReflectiveOperationException {
        Bundle reply = new Bundle();
        int scene = Settings.Global.getInt(resolver, "picture_mode", -1);
        if (!hdrAvailable(resolver, reply) || target < 0 || target > 3 ||
                (target == 0 && !"beekeeper".equals(android.os.Build.PRODUCT)))
            throw new IllegalStateException("HDR mapping unavailable for this input");
        LiveHdr hardware = new LiveHdr();
        int before = hardware.currentRaw();
        if (before < 0) throw new IllegalStateException("Live HDR mapping unavailable");
        int raw = new int[] {5, 0, 2, 1}[target];
        if (before != raw) {
            try {
                hardware.setConfig(raw);
                hardware.setAttribute(raw);
                if (hardware.currentRaw() != raw || Settings.Global.getInt(resolver, "picture_mode", -1) != scene)
                    throw new IllegalStateException("Live HDR mapping not confirmed");
            } catch (ReflectiveOperationException | RuntimeException ex) {
                if (Settings.Global.getInt(resolver, "picture_mode", -1) == scene) {
                    if (hardware.configValue() == raw) hardware.setConfig(before);
                    if (hardware.attribute() == raw) hardware.setAttribute(before);
                }
                throw ex;
            }
        }
        reply.putInt("hdr", target);
        reply.putInt("hdrRaw", raw);
        return reply;
    }

    static Bundle call(Context context, String method, String argument) throws ReflectiveOperationException {
        Bundle reply = new Bundle();
        ContentResolver resolver = context.getContentResolver();
        Class<?> type = Class.forName("mitv.display.PictureSettingsManager");
        Object panel = type.getMethod("getInstance").invoke(null);
        if (panel == null) throw new IllegalStateException("No display client");

        if ("setHdr".equals(method)) return setHdr(resolver, Integer.parseInt(argument));
        if (!"read".equals(method)) throw new IllegalArgumentException("Unknown control");
        reply.putInt("picture", 1);
        for (Field field : Field.values()) {
            try {
                int value = field.read(panel, resolver);
                if (value >= 0) reply.putInt(field.name(), value);
            } catch (ReflectiveOperationException | LinkageError | SecurityException ignored) {
                // Capabilities differ by firmware and input.
            }
        }
        try { readHdr(resolver, reply); }
        catch (ReflectiveOperationException | LinkageError | RuntimeException ignored) { }
        return reply;
    }
}
