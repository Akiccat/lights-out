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
        hdr("HdrToneMapping", "picture_hdr_tone_mapping", 0, 3),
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

    static Bundle call(Context context, String method) throws ReflectiveOperationException {
        Bundle reply = new Bundle();
        ContentResolver resolver = context.getContentResolver();
        Class<?> type = Class.forName("mitv.display.PictureSettingsManager");
        Object panel = type.getMethod("getInstance").invoke(null);
        if (panel == null) throw new IllegalStateException("No display client");

        if (!"read".equals(method)) throw new IllegalArgumentException("Unknown control");
        for (Field field : Field.values()) {
            try {
                int value = field.read(panel, resolver);
                if (value >= 0) reply.putInt(field.name(), value);
            } catch (ReflectiveOperationException | LinkageError | SecurityException ignored) {
                // Capabilities differ by firmware and input.
            }
        }
        return reply;
    }
}
