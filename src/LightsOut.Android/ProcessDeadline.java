package lightsout.runtime;

import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.ScheduledThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/** Bounds a blocking device operation in the Lights Out process that owns it. */
public final class ProcessDeadline implements AutoCloseable {
    public static final class Busy extends IllegalStateException { }
    private static final ScheduledThreadPoolExecutor timer = new ScheduledThreadPoolExecutor(1, task -> {
        Thread thread = new Thread(task, "lightsout-deadline");
        thread.setDaemon(true);
        return thread;
    });
    static {
        timer.setRemoveOnCancelPolicy(true);
        timer.setKeepAliveTime(5, TimeUnit.SECONDS);
        timer.allowCoreThreadTimeOut(true);
    }

    private static ProcessDeadline active;
    private final ScheduledFuture<?> alarm;

    private ProcessDeadline(int seconds) {
        alarm = timer.schedule(this::expire, seconds, TimeUnit.SECONDS);
    }

    public static synchronized ProcessDeadline start(int seconds) {
        if (active != null) throw new Busy();
        active = new ProcessDeadline(seconds);
        return active;
    }

    private void expire() {
        synchronized (ProcessDeadline.class) {
            if (active != this) return;
            killOwnProcess();
        }
    }

    public static void killOwnProcess() {
        try { android.os.Process.killProcess(android.os.Process.myPid()); }
        finally { Runtime.getRuntime().halt(1); }
    }

    @Override public void close() {
        synchronized (ProcessDeadline.class) {
            if (active != this) return;
            alarm.cancel(false);
            active = null;
        }
    }
}
