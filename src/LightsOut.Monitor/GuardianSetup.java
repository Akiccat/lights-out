package lightsout.monitor;

import android.content.ContentResolver;
import android.content.Context;
import android.provider.Settings;
import android.util.Log;

/**
 * Puts back the pieces an install needs and a power cycle can take away.
 *
 * This firmware stops every third-party package when the display goes to standby, and the
 * accessibility setting that makes the system rebind the guardian gets cleared with it. Both are
 * ordinary settings, so the app repairs them itself the next time it runs; WRITE_SECURE_SETTINGS
 * is granted once over ADB and survives reboots, which is why nothing here needs a user prompt.
 */
final class GuardianSetup {
    private static final String TAG = "LightsOutGuardian";

    private GuardianSetup() { }

    /** Re-adds this app to the enabled accessibility list without touching other services. */
    static void ensureAccessibility(Context context) {
        try {
            ContentResolver resolver = context.getContentResolver();
            String component = context.getPackageName() + "/" + AdbGuardianAccessibilityService.class.getName();
            String current = Settings.Secure.getString(resolver, "enabled_accessibility_services");
            if (current == null) current = "";
            if (!current.contains(component)) {
                String next = current.isEmpty() ? component : current + ":" + component;
                Settings.Secure.putString(resolver, "enabled_accessibility_services", next);
            }
            if (Settings.Secure.getInt(resolver, "accessibility_enabled", 0) != 1)
                Settings.Secure.putInt(resolver, "accessibility_enabled", 1);
        } catch (Throwable denied) {
            // The grant is missing when the app was installed without the desktop helping out.
            Log.w(TAG, "Cannot restore the accessibility binding", denied);
        }
    }
}
