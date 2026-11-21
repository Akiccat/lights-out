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
        int mode = Settings.Global.getInt(resolver, "picture_mode", -1);
        return (mode >= 15 && mode <= 19) || (mode >= 25 && mode <= 34) || mode == 76;
    }

    private static void readHdr(Object panel, ContentResolver resolver, Bundle result) throws ReflectiveOperationException {
        if (!supports("support_hdr_tone_mapping")) return;
        boolean active = hdrScene(resolver);
        result.putInt("hdrActive", active ? 1 : 0);
        if (!active || Settings.Global.getString(resolver, "picture_hdr_tone_mapping") == null) return;
        int value = current(panel, "getHdrToneMapping");
        if (value < 0) return;
        result.putInt("hdr", value);
        result.putInt("hgig", "beekeeper".equals(android.os.Build.PRODUCT) ? 1 : 0);
        result.putInt("hdrWritable", implemented(panel.getClass().getMethod("setHdrToneMapping", int.class)) ? 1 : 0);
    }

    static Bundle call(Context context, String method, String argument) throws ReflectiveOperationException {
        Bundle reply = new Bundle();
        ContentResolver resolver = context.getContentResolver();
        Class<?> type = Class.forName("mitv.display.PictureSettingsManager");
        Object panel = type.getMethod("getInstance").invoke(null);
        if (panel == null) throw new IllegalStateException("No display client");

        if ("setHdr".equals(method)) {
            int target = Integer.parseInt(argument);
            readHdr(panel, resolver, reply);
            int before = reply.getInt("hdr", -1);
            if (reply.getInt("hdrWritable") != 1 || before < 0 || before > 3 || target < 0 || target > 3
                    || (target == 0 && reply.getInt("hgig") != 1))
                throw new IllegalStateException("HDR mapping unavailable for this input");
            if (before != target && !Boolean.TRUE.equals(panel.getClass().getMethod("setHdrToneMapping", int.class).invoke(panel, target)))
                throw new IllegalStateException("Display rejected HDR mapping");
            reply.putInt("hdr", current(panel, "getHdrToneMapping"));
            return reply;
        }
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
        try { readHdr(panel, resolver, reply); }
        catch (ReflectiveOperationException | LinkageError | SecurityException ignored) { }
        return reply;
    }
}
