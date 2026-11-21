package lightsout.monitor;

import android.app.AlarmManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.os.SystemClock;

/**
 * Brings wireless ADB back after a restart, a wake, or any moment when the daemon has stopped.
 * The check is cheap: it only asks whether the port is already held before doing anything.
 */
public final class GuardianReceiver extends BroadcastReceiver {
    private static final String ACTION_CHECK = "lightsout.monitor.GUARDIAN_CHECK";
    private static final long FIRST_CHECK = 20_000;
    private static final long INTERVAL = 30 * 60 * 1000;

    @Override public void onReceive(Context context, Intent intent) {
        final PendingResult pending = goAsync();
        final String action = intent == null || intent.getAction() == null ? "" : intent.getAction();
        final Context app = context.getApplicationContext();
        new Thread(() -> {
            try {
                schedule(app);
                // Give the rest of the system a moment before touching the daemon.
                if (Intent.ACTION_BOOT_COMPLETED.equals(action) || Intent.ACTION_LOCKED_BOOT_COMPLETED.equals(action)) {
                    try { Thread.sleep(FIRST_CHECK); } catch (InterruptedException ignored) { }
                }
                if (!AdbKeepAlive.listening()) AdbKeepAlive.restore(app);
            } catch (Throwable ignored) {
                // A guardian that throws would be disabled by the system; stay quiet.
            } finally {
                pending.finish();
            }
        }, "lightsout-guardian").start();
    }

    /** Arms the periodic check; safe to call repeatedly. */
    static void schedule(Context context) {
        AlarmManager alarms = (AlarmManager) context.getSystemService(Context.ALARM_SERVICE);
        if (alarms == null) return;
        Intent intent = new Intent(context, GuardianReceiver.class).setAction(ACTION_CHECK);
        PendingIntent pending = PendingIntent.getBroadcast(context, 1, intent,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        alarms.setInexactRepeating(AlarmManager.ELAPSED_REALTIME,
                SystemClock.elapsedRealtime() + INTERVAL, INTERVAL, pending);
    }
}
