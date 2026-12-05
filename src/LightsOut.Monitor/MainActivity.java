package lightsout.monitor;

import android.app.Activity;
import android.graphics.Color;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * The only screen the companion has, and the only way to start it on this firmware.
 *
 * Standby force-stops third-party packages, which cancels the guardian's jobs, kills its service
 * and leaves the package stopped; a stopped package gets no boot broadcast and the system will not
 * rebind its accessibility service. Nothing inside the package can undo that, so the user has to
 * open something. Before this activity existed there was nothing to open.
 *
 * Opening it clears the stopped state, writes the accessibility setting back, starts the service
 * and runs one pass, which is enough to bring wireless ADB up again.
 */
public final class MainActivity extends Activity {
    private final Handler ticker = new Handler(Looper.getMainLooper());
    // Probing the port blocks for up to half a second and waits behind the guardian's own pass, so
    // it must not run on the main thread. One worker keeps the reads in order and bounded.
    private final ExecutorService reader = Executors.newSingleThreadExecutor(task -> {
        Thread thread = new Thread(task, "lightsout-guardian-ui");
        thread.setDaemon(true);
        return thread;
    });
    private TextView status;
    private final Runnable refresh = new Runnable() {
        @Override public void run() {
            reader.execute(() -> {
                String text = describe();
                ticker.post(() -> { if (status != null) status.setText(text); });
            });
            ticker.postDelayed(this, 2000L);
        }
    };

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(buildContent());

        GuardianSetup.ensureAccessibility(this);
        GuardianService.start(this);
        GuardianJobService.arm(this);
        ticker.post(refresh);
    }

    @Override protected void onDestroy() {
        ticker.removeCallbacks(refresh);
        status = null;
        reader.shutdownNow();
        super.onDestroy();
    }

    private View buildContent() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.CENTER);
        root.setBackgroundColor(Color.rgb(0x14, 0x15, 0x0F));
        root.setPadding(dp(56), dp(40), dp(56), dp(40));
        root.addView(text("Lights Out · 显示器控制", 0xFFF9EA, 30, 0));
        status = text("正在检查无线 ADB…", 0xD6E6D7, 19, dp(22));
        root.addView(status);
        root.addView(text("保持无线 ADB 可用。待机后回来如果电脑连不上，打开这个界面等几秒即可。按返回键退出。",
                0x9CA08E, 14, dp(10)));
        return root;
    }

    private TextView text(String value, int rgb, int size, int padding) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextColor(Color.rgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF));
        view.setTextSize(TypedValue.COMPLEX_UNIT_SP, size);
        view.setGravity(Gravity.CENTER);
        if (padding > 0) view.setPadding(0, padding, 0, 0);
        return view;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private String describe() {
        try {
            // status() already probes the port and reports adbd=up|down, so reading it a second
            // time here would only double the blocking for no new information.
            String state = AdbKeepAlive.status(this);
            boolean up = state.startsWith("adbd=up");
            return (up ? "无线 ADB 已开启" : "无线 ADB 未开启，正在尝试恢复…")
                    + "\n\n" + state + "\n" + AdbKeepAlive.configuration(this);
        } catch (Throwable failure) {
            return "状态读取失败：" + failure.getClass().getSimpleName();
        }
    }
}
