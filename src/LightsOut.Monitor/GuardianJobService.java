package lightsout.monitor;

import android.app.job.JobParameters;
import android.app.job.JobService;

/**
 * Runs the ADB restore from a persisted job.
 *
 * A persisted job is held by the system and re-queued after a restart, which is how this reaches
 * the companion when the boot broadcast is filtered: the system starts the process itself instead
 * of delivering a broadcast to it.
 */
public final class GuardianJobService extends JobService {
    private static final String TAG = "LightsOutGuardian";
    /** Anything inside this window after boot is treated as the restart case. */
    private static final long BOOT_WINDOW = 15 * 60 * 1000;

    @Override public boolean onStartJob(JobParameters parameters) {
        android.util.Log.i(TAG, "job started, adbd=" + (AdbKeepAlive.listening() ? "up" : "down"));
        final boolean afterRestart = android.os.SystemClock.elapsedRealtime() < BOOT_WINDOW;
        new Thread(() -> {
            try {
                // Right after a restart the port is always missing, so there is nothing to check.
                if (afterRestart) AdbKeepAlive.restore(this);
                else AdbKeepAlive.ensure(this);
            } catch (Throwable ignored) {
                // A job that throws would be marked failed; the periodic run will try again.
            } finally {
                jobFinished(parameters, false);
            }
        }, "lightsout-job").start();
        return true;
    }

    @Override public boolean onStopJob(JobParameters parameters) {
        return false;
    }
}
