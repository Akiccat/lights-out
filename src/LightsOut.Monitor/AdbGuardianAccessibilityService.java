package lightsout.monitor;

import android.accessibilityservice.AccessibilityService;
import android.view.accessibility.AccessibilityEvent;

/**
 * Gives the guardian an entry that the firmware cannot cancel.
 *
 * Enabled accessibility services are bound by the system itself, including after a restart, so this
 * is the one component that comes back without a broadcast, a job or a user tap. It does no
 * accessibility work of its own; being connected is the whole point.
 */
public final class AdbGuardianAccessibilityService extends AccessibilityService {
    @Override protected void onServiceConnected() {
        super.onServiceConnected();
        GuardianService.start(this);
        GuardianJobService.arm(this);
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) { }

    @Override public void onInterrupt() { }
}
