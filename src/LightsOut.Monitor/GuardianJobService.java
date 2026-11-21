package lightsout.monitor;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;

/**
 * The only entry that restores wireless ADB.
 *
 * This firmware drops boot broadcasts aimed at third-party packages, so nothing here listens for
 * one. A persisted job is re-queued by the system itself after a restart, which is the one path the
 * firmware cannot filter out. Measured on the display: the system started this service about two
 * minutes after boot without any broadcast being delivered.
 *
 * Two cadences ride that same entry. While the daemon is missing the job asks to run again in
 * thirty seconds; once the port answers it settles on a half-hour beat that the system keeps
 * re-queuing by itself.
 *
 * The fast chain uses two slots that take turns. Scheduling the id that is currently running makes
 * the framework cancel it, so a single id would restart itself every few milliseconds instead of
 * waiting out the delay.
 */
public final class GuardianJobService extends JobService {
    private static final String TAG = "LightsOutGuardian";
    /** Retry gap until the port answers; the daemon needs seconds, not minutes. */
    static final long FAST_DELAY = 30_000L;
    /** Steady beat once it answers. */
    static final long STEADY_PERIOD = 30 * 60 * 1000L;
    static final int JOB_STEADY = 1;
    static final int JOB_FAST_A = 2;
    static final int JOB_FAST_B = 3;
    /** Both slots can be delivered at once; the restore flips settings and must not interleave. */
    private static final Object LOCK = new Object();
    /** Set while a job is executing, so a status call cannot re-schedule the running id. */
    private static volatile boolean RUNNING;

    /** True while this service is executing, which means the queue must not be touched. */
    static boolean busy() {
        return RUNNING;
    }

    @Override public boolean onStartJob(final JobParameters parameters) {
        final int id = parameters.getJobId();
        final boolean reachable = AdbKeepAlive.listening();
        RUNNING = true;
        android.util.Log.i(TAG, "job " + id + " started, adbd=" + (reachable ? "up" : "down"));
        new Thread(() -> {
            boolean ready = reachable;
            try {
                synchronized (LOCK) {
                    if (!ready) {
                        try { AdbKeepAlive.restore(GuardianJobService.this); } catch (Throwable ignored) { }
                        ready = AdbKeepAlive.listening();
                    }
                    if (ready) {
                        cancelFast(GuardianJobService.this, id);
                        // Only a fast run has to put the beat back; a steady run is periodic and the
                        // system already queued its next occurrence.
                        if (id != JOB_STEADY) armSteady(GuardianJobService.this);
                    } else {
                        armFast(GuardianJobService.this, FAST_DELAY, id);
                    }
                    android.util.Log.i(TAG, "job " + id + " done, adbd=" + (ready ? "up" : "down"));
                }
            } finally {
                jobFinished(parameters, false);
                RUNNING = false;
            }
        }, "lightsout-job").start();
        return true;
    }

    @Override public boolean onStopJob(JobParameters parameters) {
        RUNNING = false;
        return false;
    }

    /**
     * Queues the half-hour beat. Re-scheduling a job that is already queued restarts its period
     * and can run it again, so an unchanged one is left alone; only a period left behind by an
     * older component is replaced. Never call this for the id that is running.
     */
    static void armSteady(Context context) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        JobInfo queued = jobs.getPendingJob(JOB_STEADY);
        if (queued != null && queued.getIntervalMillis() == STEADY_PERIOD) return;
        jobs.schedule(new JobInfo.Builder(JOB_STEADY, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setPeriodic(STEADY_PERIOD)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build());
    }

    /** Queues the next fast check, choosing whichever slot is not the one running. */
    static void armFast(Context context, long delayMillis, int running) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        int id = running == JOB_FAST_A ? JOB_FAST_B : JOB_FAST_A;
        int idle = id == JOB_FAST_A ? JOB_FAST_B : JOB_FAST_A;
        if (idle != running) jobs.cancel(idle);
        jobs.schedule(new JobInfo.Builder(id, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setMinimumLatency(Math.max(0L, delayMillis))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build());
    }

    /** For callers outside a job, where there is no running id to protect. */
    static void armFast(Context context, long delayMillis) {
        armFast(context, delayMillis, 0);
    }

    /** Drops the fast chain, leaving the running slot alone so it can finish. */
    static void cancelFast(Context context, int running) {
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        if (running != JOB_FAST_A) jobs.cancel(JOB_FAST_A);
        if (running != JOB_FAST_B) jobs.cancel(JOB_FAST_B);
    }

    private static JobScheduler scheduler(Context context) {
        return (JobScheduler) context.getSystemService(Context.JOB_SCHEDULER_SERVICE);
    }
}
