package lightsout.monitor;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/**
 * Starts the guardian as soon as the display comes back.
 *
 * A persisted job survives a restart only while the package is not stopped. This firmware
 * force-stops every third-party package when it powers down, so the firmware-specific boot
 * broadcasts below are the only second chance; the Xiaomi and Mitv actions are included because
 * the generic one is not always delivered to third-party packages here.
 */
public final class BootReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        if (context == null) return;
        GuardianService.start(context);
        GuardianJobService.arm(context);
    }
}
