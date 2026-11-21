/**
 * One shared vendor class loader for every tool in this process.
 *
 * The MediaTek bridge loads its JNI library into whichever loader opened it, and the runtime
 * refuses a second loader for the same library. The resident daemon serves several tools, so
 * they all have to come from the same loader instance instead of building one each.
 */
final class PanelLoader {
    private static final String CONFIG_JAR = "/system/framework/mitvmiddlewareimpl.jar";
    private static final String CONFIG_APK = "/system_ext/priv-app/TvServices/TvServices.apk";
    private static final String NATIVE_LIBS = "/vendor/lib64:/system/lib64:/system_ext/lib64";

    private static ClassLoader shared;

    private PanelLoader() { }

    static synchronized ClassLoader vendor() throws Exception {
        if (shared == null) {
            java.lang.reflect.Constructor<?> constructor = Class.forName("dalvik.system.PathClassLoader")
                    .getConstructor(String.class, String.class, ClassLoader.class);
            shared = (ClassLoader) constructor.newInstance(
                    CONFIG_JAR + ":" + CONFIG_APK, NATIVE_LIBS, ClassLoader.getSystemClassLoader());
        }
        return shared;
    }
}
