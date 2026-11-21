package lightsout.monitor;

import android.app.AlarmManager;
import android.app.PendingIntent;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.BroadcastReceiver;
import android.content.ComponentName;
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
    private static final long SETTLED_CHECK = 5_000;
    private static final long ALARM_INTERVAL = 30 * 60 * 1000;
    /** The job is the path that survives a restart, so it retries more often. */
    private static final long JOB_INTERVAL = 15 * 60 * 1000;
    private static final int JOB_ID = 1;

    @Override public void onReceive(Context context, Intent intent) {
        final PendingResult pending = goAsync();
        final String action = intent == null || intent.getAction() == null ? "" : intent.getAction();
        final Context app = context.getApplicationContext();
        android.util.Log.i("LightsOutGuardian", "receiver: " + action);
        new Thread(() -> {
            try {
                schedule(app);
                // Give the rest of the system a moment before touching the daemon. The boot
                // broadcast arrives before the network is ready; the later ones do not.
                if (Intent.ACTION_BOOT_COMPLETED.equals(action) || Intent.ACTION_LOCKED_BOOT_COMPLETED.equals(action)) {
                    try { Thread.sleep(FIRST_CHECK); } catch (InterruptedException ignored) { }
                } else if (!ACTION_CHECK.equals(action)) {
                    try { Thread.sleep(SETTLED_CHECK); } catch (InterruptedException ignored) { }
                }
                boolean restart = Intent.ACTION_BOOT_COMPLETED.equals(action)
                        || Intent.ACTION_LOCKED_BOOT_COMPLETED.equals(action);
                if (restart) AdbKeepAlive.restore(app);
                else AdbKeepAlive.ensure(app);
            } catch (Throwable ignored) {
                // A guardian that throws would be disabled by the system; stay quiet.
            } finally {
                pending.finish();
            }
        }, "lightsout-guardian").start();
    }

    /** Runs one check after the given delay; used to verify the restore on a live display. */
    static void scheduleSoon(Context context, long delayMillis) {
        JobScheduler jobs = (JobScheduler) context.getSystemService(Context.JOB_SCHEDULER_SERVICE);
        if (jobs == null) return;
        JobInfo job = new JobInfo.Builder(JOB_ID + 1, new ComponentName(context, GuardianJobService.class))
                .setMinimumLatency(Math.max(0, delayMillis))
                .build();
        jobs.schedule(job);
    }

    /** Arms the periodic check; safe to call repeatedly. */
    static void schedule(Context context) {
        AlarmManager alarms = (AlarmManager) context.getSystemService(Context.ALARM_SERVICE);
        if (alarms != null) {
            Intent intent = new Intent(context, GuardianReceiver.class).setAction(ACTION_CHECK);
            PendingIntent pending = PendingIntent.getBroadcast(context, 1, intent,
                    PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
            alarms.setInexactRepeating(AlarmManager.ELAPSED_REALTIME,
                    SystemClock.elapsedRealtime() + ALARM_INTERVAL, ALARM_INTERVAL, pending);
        }
        // The system re-queues a persisted job by itself after a restart, so this path does not
        // depend on the boot broadcast being delivered to this package.
        JobScheduler jobs = (JobScheduler) context.getSystemService(Context.JOB_SCHEDULER_SERVICE);
        if (jobs == null) return;
        JobInfo job = new JobInfo.Builder(JOB_ID, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setPeriodic(JOB_INTERVAL)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build();
        jobs.schedule(job);
    }
}
