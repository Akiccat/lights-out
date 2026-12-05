package lightsout.monitor;

import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.util.Log;

/**
 * Keeps the guardian inside a live process and drives the periodic check.
 *
 * The job chain alone is not enough here: powering the display down force-stops every third-party
 * package, which cancels persisted jobs and leaves the package stopped until something starts it
 * again. A started service is one of the few states the boot receiver and the accessibility
 * binding can bring back.
 *
 * There is no notification and no foreground promotion. This firmware refuses to promote a
 * third-party service ({@code AppsRelaunchController: Refused to start foreground service}), and
 * the accessibility binding already holds the process above the cached state, so a notification
 * would buy nothing.
 *
 * This thread owns the cadence. The job queue is kept armed only as a dead-man switch, so the
 * display is not checked twice per interval.
 */
public final class GuardianService extends Service {
    private static final String TAG = "LightsOutGuardian";
    private static volatile boolean running;
    private static volatile Thread worker;

    /** Starts the service from anywhere that may run in the background. */
    static void start(Context context) {
        if (running) return;
        try { context.startService(new Intent(context, GuardianService.class)); }
        catch (RuntimeException refused) { Log.w(TAG, "Service start refused", refused); }
    }

    /** True while the check loop is actually alive in this process. */
    static boolean isRunning() {
        Thread thread = worker;
        return running && thread != null && thread.isAlive();
    }

    @Override public void onCreate() {
        super.onCreate();
        // Standby can clear the accessibility setting along with the process; the app repairs it
        // whenever it runs again.
        GuardianSetup.ensureAccessibility(this);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (worker == null || !worker.isAlive()) {
            running = true;
            worker = new Thread(this::loop, "lightsout-guardian-service");
            worker.start();
        }
        return START_STICKY;
    }

    private void loop() {
        while (running) {
            try {
                if (!AdbKeepAlive.enabled(this)) break;
                AdbKeepAlive.check(this);
                // Keeps the fallback queued. The job only takes over once this loop is gone, so a
                // kill without a force-stop still leaves one path back into the package.
                GuardianJobService.arm(this);
            } catch (Throwable ignored) {
                // A failed pass is recorded by AdbKeepAlive itself; the loop must not die on it.
            }
            try { Thread.sleep(Math.max(30_000L, AdbKeepAlive.interval(this))); }
            catch (InterruptedException stop) { Thread.currentThread().interrupt(); break; }
        }
        running = false;
        stopSelf();
    }

    @Override public void onDestroy() {
        running = false;
        Thread thread = worker;
        worker = null;
        if (thread != null) thread.interrupt();
        super.onDestroy();
    }

    @Override public android.os.IBinder onBind(Intent intent) { return null; }
}
