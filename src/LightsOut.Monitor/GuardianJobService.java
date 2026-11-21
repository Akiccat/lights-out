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

    @Override public boolean onStartJob(JobParameters parameters) {
        android.util.Log.i(TAG, "job started, adbd=" + (AdbKeepAlive.listening() ? "up" : "down"));
        new Thread(() -> {
            try {
                if (!AdbKeepAlive.listening()) AdbKeepAlive.restore(this);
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
