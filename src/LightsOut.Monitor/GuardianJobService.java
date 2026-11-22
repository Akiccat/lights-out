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
 * one-shot job stores the configured gap instead. The job re-arms itself at the end of every pass,
 * so the queue always holds exactly one pending check and a restart waits that gap, not a period.
 *
 * The gap comes from the user's setting once the daemon answers, and drops to {@link #RETRY} while
 * it is missing, so a dropout is chased every few seconds until it comes back.
 *
 * Two ids take turns because re-scheduling the id that is currently running makes the framework
 * cancel it, which turns a single id into a restart loop every few milliseconds.
 */
public final class GuardianJobService extends JobService {
    private static final String TAG = "LightsOutGuardian";
    /**
     * Gap used while the port is missing. The system adds its own scheduling slack on top: measured
     * on this display, fifteen seconds lands at twenty to fifty-five.
     */
    static final long RETRY = 15_000L;
    static final int JOB_A = 1;
    static final int JOB_B = 2;
    /** A status call while a pass is running must not touch the queue. */
    private static volatile boolean RUNNING;

    static boolean busy() {
        return RUNNING;
    }

    @Override public boolean onStartJob(final JobParameters parameters) {
        final int id = parameters.getJobId();
        if (!AdbKeepAlive.enabled(this)) {
            android.util.Log.i(TAG, "pass " + id + ": disabled, chain stops");
            cancelOther(this, id);
            jobFinished(parameters, false);
            return false;
        }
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
                long next = result.contains("adbd=up") ? AdbKeepAlive.interval(GuardianJobService.this) : RETRY;
                armNext(GuardianJobService.this, id, next);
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
        if (RUNNING || !AdbKeepAlive.enabled(context)) return;
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        if (jobs.getPendingJob(JOB_A) != null || jobs.getPendingJob(JOB_B) != null) return;
        jobs.schedule(new JobInfo.Builder(JOB_A, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setMinimumLatency(0)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build());
    }

    /** Drops both slots, which is how a disabled guardian stops waking the display. */
    static void stop(Context context) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        jobs.cancel(JOB_A);
        jobs.cancel(JOB_B);
    }

    private static void cancelOther(Context context, int running) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        if (running != JOB_A) jobs.cancel(JOB_A);
        if (running != JOB_B) jobs.cancel(JOB_B);
    }

    private static JobScheduler scheduler(Context context) {
        return (JobScheduler) context.getSystemService(Context.JOB_SCHEDULER_SERVICE);
    }
}
