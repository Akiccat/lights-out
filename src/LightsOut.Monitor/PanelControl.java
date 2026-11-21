package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.os.Bundle;
import android.provider.Settings;
import java.lang.reflect.Method;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;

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

    private static boolean hasLampSettings(ContentResolver resolver, Object panel) throws ReflectiveOperationException {
        Class<?> config = Class.forName("mitv.common.ConfigurationManager");
        Object manager = config.getMethod("getInstance").invoke(null);
        return "YES".equals(config.getMethod("queryTvConfigByKey", String.class).invoke(manager, "support_pm2_monitor"))
            && implemented(panel.getClass().getMethod("setColorfulLedState", int.class, int.class))
            && valid(resolver, "atmosphere_light_switcher_pm2", 4)
            && valid(resolver, "atmosphere_light_illumination", 14)
            && valid(resolver, "atmosphere_light_color_temp", 2)
            && valid(resolver, "atmosphere_light_color_value", 4);
    }

    private static FutureTask<Boolean> lightTransport;

    private static synchronized boolean lampAvailable() {
        if (lightTransport == null) {
            lightTransport = new FutureTask<>(() -> {
                Class<?> api = Class.forName("com.mitv.mtvapiclientwrapper.MiTvApiManagerProxy");
                Object client = api.getMethod("getInstance").invoke(null);
                return api.getMethod("getMiTvFApiSysCfg").invoke(client) != null;
            });
            Thread probe = new Thread(lightTransport, "lightsout-lamp-check");
            probe.setDaemon(true);
            probe.start();
        }
        try { return lightTransport.get(1, TimeUnit.SECONDS); }
        catch (InterruptedException ex) { Thread.currentThread().interrupt(); return false; }
        catch (java.util.concurrent.ExecutionException | java.util.concurrent.TimeoutException ex) { return false; }
    }

    private static boolean valid(ContentResolver resolver, String key, int max) {
        int value = Settings.Global.getInt(resolver, key, -1);
        return value >= 0 && value <= max;
    }

    static Bundle call(Context context, String method) throws ReflectiveOperationException {
        Bundle reply = new Bundle();
        ContentResolver resolver = context.getContentResolver();
        Class<?> type = Class.forName("mitv.display.PictureSettingsManager");
        Object panel = type.getMethod("getInstance").invoke(null);
        if (panel == null) throw new IllegalStateException("No display client");

        if ("read".equals(method)) {
            for (Field field : Field.values()) {
                try {
                    int value = field.read(panel, resolver);
                    if (value >= 0) reply.putInt(field.name(), value);
                } catch (ReflectiveOperationException | LinkageError | SecurityException ignored) {
                    // Capabilities differ by firmware and input.
                }
            }
            try {
                if (hasLampSettings(resolver, panel)) reply.putInt("pm2Light", lampAvailable() ? 1 : 0);
            } catch (ReflectiveOperationException | LinkageError | SecurityException ignored) { }
        } else if ("applyLight".equals(method) && hasLampSettings(resolver, panel) && lampAvailable()) {
            // On PM2 the SDK reads the mode, brightness, temperature and color from the saved settings.
            int mode = Settings.Global.getInt(resolver, "atmosphere_light_switcher_pm2", -1);
            type.getMethod("setColorfulLedState", int.class, int.class).invoke(panel, mode, 0);
            reply.putInt("submitted", 1);
        } else {
            throw new IllegalArgumentException("Unknown control");
        }
        return reply;
    }
}
