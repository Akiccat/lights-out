package lightsout.monitor;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.os.IBinder;
import android.util.Log;

/**
 * Keeps the guardian inside a live process.
 *
 * The job chain alone is not enough here: powering the display down force-stops every third-party
 * package, which cancels persisted jobs and leaves the package stopped until something starts it
 * again. A started service is one of the few states that comes back through the boot receiver and
 * the accessibility service, and it keeps the job queue armed as a second entry.
 *
 * This firmware refuses to promote a third-party service to foreground
 * ({@code AppsRelaunchController: Refused to start foreground service}), so the notification is
 * attempted and dropped rather than treated as a requirement. The accessibility binding already
 * keeps the process above the cached state.
 */
public final class GuardianService extends Service {
    private static final String TAG = "LightsOutGuardian";
    private static final String CHANNEL = "guardian";
    private static final int NOTIFICATION = 1;
    private static volatile boolean running;
    private Thread worker;

    /** Starts the service from anywhere that may run in the background. */
    static void start(Context context) {
        if (running) return;
        try { context.startService(new Intent(context, GuardianService.class)); }
        catch (RuntimeException refused) { Log.w(TAG, "Service start refused", refused); }
    }

    @Override public void onCreate() {
        super.onCreate();
        NotificationManager manager = (NotificationManager)getSystemService(NOTIFICATION_SERVICE);
        if (manager != null) {
            NotificationChannel channel = new NotificationChannel(CHANNEL, "ADB 保活",
                    NotificationManager.IMPORTANCE_MIN);
            channel.setShowBadge(false);
            manager.createNotificationChannel(channel);
        }
        // The firmware rejects the promotion for third-party packages; a started service still
        // keeps the process, so the refusal is not fatal.
        try {
            Notification.Builder builder = new Notification.Builder(this, CHANNEL)
                    .setSmallIcon(android.R.drawable.stat_notify_sync)
                    .setContentTitle("Lights Out")
                    .setContentText("保持无线 ADB 可用")
                    .setOngoing(true)
                    .setOnlyAlertOnce(true);
            startForeground(NOTIFICATION, builder.build());
        } catch (RuntimeException refused) {
            Log.w(TAG, "Foreground promotion refused", refused);
        }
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
                // The queue stays armed even while this service is alive, so a kill still leaves
                // one path back into the process.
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
        if (worker != null) worker.interrupt();
        worker = null;
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
