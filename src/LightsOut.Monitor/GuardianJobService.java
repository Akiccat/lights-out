package lightsout.monitor;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;
import android.os.SystemClock;

/**
 * The guardian's fallback entry, not its clock.
 *
 * {@link GuardianService} owns the cadence and runs the check itself; this queue is kept armed so
 * that a process killed without a force-stop still has one path back. A run that finds the service
 * alive only re-arms itself and does no work, which is what keeps the display from being checked
 * twice per interval.
 *
 * A persisted job survives a restart while the package is not stopped, but this firmware
 * force-stops every third-party package when it powers down, which cancels the queue outright. The
 * boot receiver, the started service and the accessibility binding are what bring the package back
 * in that case.
 *
 * There is no periodic job. A periodic job stores "one interval" as its next run time, so after a
 * restart the first pass waits a full period; measured on this display that was 28 minutes. A
 * one-shot job stores the configured gap instead. The job re-arms itself at the end of every pass,
 * so the queue always holds exactly one pending check and a restart waits that gap, not a period.
 *
 * Healthy checks follow the user's interval. Repeated failures back off and offline checks
 * wait at least a minute.
 *
 * Two ids take turns because re-scheduling the id that is currently running makes the framework
 * cancel it, which turns a single id into a restart loop every few milliseconds.
 */
public final class GuardianJobService extends JobService {
    private static final String TAG = "LightsOutGuardian";
    private static volatile long stopGeneration;
    static final int JOB_A = 1;
    static final int JOB_B = 2;
    /** A status call while a pass is running must not touch the queue. */
    private static JobParameters active;
    private static boolean stopped;
    private static long lastQueueCheck = -60_000L;

    @Override public boolean onStartJob(final JobParameters parameters) {
        final int id = parameters.getJobId();
        synchronized (GuardianJobService.class) {
            if (!AdbKeepAlive.enabled(this)) {
                cancelOther(this, id);
                return false;
            }
            if (active != null) {
                // A cancelled worker may still be inside a firmware call. Never overlap passes.
                if (stopped) armNext(this, id, AdbKeepAlive.interval(this));
                return false;
            }
            // The service owns the cadence while it is alive. This run only refreshes the fallback
            // slot, so the display is not checked twice per interval.
            if (GuardianService.isRunning()) {
                armNext(this, id, AdbKeepAlive.interval(this));
                return false;
            }
            active = parameters;
            stopped = false;
        }
        new Thread(() -> {
            String result;
            try {
                result = AdbKeepAlive.check(this, () -> isStopped(parameters));
            } catch (Throwable failure) {
                result = "error=" + failure.getClass().getSimpleName();
            }
            android.util.Log.i(TAG, "pass " + id + ": " + result);
            synchronized (GuardianJobService.class) {
                boolean reschedule = false;
                try {
                    if (!stopped && AdbKeepAlive.enabled(this))
                        reschedule = !armNext(this, id, AdbKeepAlive.nextDelay(this, result));
                } catch (RuntimeException unavailable) {
                    reschedule = true;
                    android.util.Log.w(TAG, "Could not schedule the next check", unavailable);
                } finally {
                    active = null;
                    if (!stopped) jobFinished(parameters, reschedule);
                }
            }
        }, "lightsout-guardian").start();
        return true;
    }

    @Override public boolean onStopJob(JobParameters parameters) {
        synchronized (GuardianJobService.class) {
            if (active == null || active.getJobId() != parameters.getJobId()) return false;
            boolean systemInterrupted = !stopped && AdbKeepAlive.enabled(this);
            stopped = true;
            return systemInterrupted;
        }
    }

    private static synchronized boolean isStopped(JobParameters parameters) {
        return stopped || active != parameters;
    }

    /** Queues one check after the given delay on whichever slot is not running. */
    static synchronized boolean armNext(Context context, int running, long delayMillis) {
        if (!AdbKeepAlive.enabled(context) || (running == 0 && active != null)) return false;
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return false;
        int id = running == JOB_A ? JOB_B : JOB_A;
        if (running == 0) jobs.cancel(JOB_B);
        return schedule(context, jobs, id, delayMillis);
    }

    private static boolean schedule(Context context, JobScheduler jobs, int id, long delayMillis) {
        return jobs.schedule(new JobInfo.Builder(id, new ComponentName(context, GuardianJobService.class))
                .setPersisted(true)
                .setMinimumLatency(Math.max(0L, delayMillis))
                .setBackoffCriteria(Math.max(60_000L, AdbKeepAlive.interval(context)), JobInfo.BACKOFF_POLICY_EXPONENTIAL)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_NONE)
                .build()) == JobScheduler.RESULT_SUCCESS;
    }

    /**
     * Makes sure a check is queued at all; used when the package is touched from outside, which is
     * also what happens right after an install. Repeat calls are no-ops while a chain exists.
     */
    static synchronized void arm(Context context) {
        if ((active != null && !stopped) || !AdbKeepAlive.enabled(context)) return;
        long now = SystemClock.elapsedRealtime();
        if (now - lastQueueCheck < 60_000L) return;
        lastQueueCheck = now;
        JobScheduler jobs = scheduler(context);
        if (jobs == null) return;
        if (active != null) {
            int other = active.getJobId() == JOB_A ? JOB_B : JOB_A;
            if (jobs.getPendingJob(other) == null) armNext(context, active.getJobId(), AdbKeepAlive.interval(context));
            return;
        }
        if (jobs.getPendingJob(JOB_A) != null || jobs.getPendingJob(JOB_B) != null) return;
        schedule(context, jobs, JOB_A, 0);
    }

    static long stopGeneration() { return stopGeneration; }

    /** Drops both slots, which is how a disabled guardian stops waking the display. */
    static synchronized void stop(Context context) {
        stopped = true;
        stopGeneration++;
        lastQueueCheck = -60_000L;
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
