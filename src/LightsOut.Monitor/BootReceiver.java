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
 *
 * 每次真的收到广播都留一条记录：stopped 的包收不到隐式广播，所以这条记录本身就是
 * “关机时没有被 force-stop”的直接证据，比事后看服务还活着更可靠。
 */
public final class BootReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        if (context == null) return;
        try { AdbKeepAlive.markBoot(context, intent == null ? null : intent.getAction()); }
        catch (RuntimeException ignored) { }
        GuardianService.start(context);
        GuardianJobService.arm(context);
    }
}
