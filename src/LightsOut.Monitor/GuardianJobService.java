package lightsout.monitor;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;

/**
 * The only entry that keeps wireless ADB alive.
 *
 * This firmware drops boot broadcasts aimed at third-party packages, so nothing here listens for
 * one. A persisted job is re-queued by the system itself after a restart, which is the one path the
 * firmware cannot filter out.
 *
 * There is no periodic job. A periodic job stores "one interval" as its next run time, so after a
 * restart the first pass waits a full period; measured on this display that was 28 minutes. A
 * one-shot job instead stores "sixty seconds from now", so after a restart the first pass is about a
 * minute out. The job therefore re-arms itself at the end of every pass: the queue always holds
 * exactly one pending check.
 *
 * Two ids take turns because re-scheduling the id that is currently running makes the framework
 * cancel it, which turns a single id into a restart loop every few milliseconds.
 */
public final class GuardianJobService extends JobService {
    private static final String TAG = "LightsOutGuardian";
    /**
     * Requested gap between passes. The system adds its own scheduling slack on top: measured on
     * this display, fifteen seconds lands at thirty to fifty seconds and a minute lands at two
     * minutes, so the short value is used and the extra time is not multiplied.
     */
    static final long TICK = 15_000L;
    static final int JOB_A = 1;
    static final int JOB_B = 2;
    /** A status call while a pass is running must not touch the queue. */
    private static volatile boolean RUNNING;

    static boolean busy() {
        return RUNNING;
    }

    @Override public boolean onStartJob(final JobParameters parameters) {
        final int id = parameters.getJobId();
        RUNNING = true;
        new Thread(() -> {
            String result;
            try {
                result = AdbKeepAlive.check(GuardianJobService.this);
            } catch (Throwable failure) {
                result = "error=" + failure.getClass().getSimpleName();
            }
            android.util.Log.i(TAG, "pass " + id + ": " + result);
            try {
                // Arm the next pass before finishing this one, so an interrupt cannot break the
                // chain. The idle slot is used, so the running id is left alone.
                armNext(GuardianJobService.this, id, TICK);
            } finally {
                RUNNING = false;
                jobFinished(parameters, false);
            }
        }, "lightsout-guardian").start();
        return true;
    }

    @Override public boolean onStopJob(JobParameters parameters) {
        RUNNING = false;
        return false;
    }

    /** Queues one check after the given delay on whichever slot is not running. */
    static void armNext(Context context, int running, long delayMillis) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        int id = running == JOB_A ? JOB_B : JOB_A;
        jobs.cancel(id);
        jobs.schedule(new JobInfo.Builder(id, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setMinimumLatency(Math.max(0L, delayMillis))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build());
    }

    /**
     * Makes sure a check is queued at all; used when the package is touched from outside, which is
     * also what happens right after an install. Repeat calls are no-ops while a chain exists.
     */
    static void arm(Context context) {
        if (RUNNING) return;
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        if (jobs.getPendingJob(JOB_A) != null || jobs.getPendingJob(JOB_B) != null) return;
        jobs.schedule(new JobInfo.Builder(JOB_A, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setMinimumLatency(0)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build());
    }

    private static JobScheduler scheduler(Context context) {
        return (JobScheduler) context.getSystemService(Context.JOB_SCHEDULER_SERVICE);
    }
}
