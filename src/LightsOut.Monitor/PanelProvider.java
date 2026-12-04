package lightsout.monitor;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.content.Context;
import android.content.pm.PackageInfo;
import android.database.Cursor;
import android.net.Uri;
import android.os.Binder;
import android.os.Bundle;
import lightsout.runtime.ProcessDeadline;

public final class PanelProvider extends ContentProvider {
    @Override public boolean onCreate() { return true; }

    @Override public Bundle call(String method, String key, Bundle extras) {
        if (Binder.getCallingUid() != 2000) throw new SecurityException("ADB shell only");
        Bundle result = new Bundle();
        // First contact with the package is also what puts the guardian into the system queue.
        // A pass that is already running must not re-schedule itself, so it is left alone.
        Context context = getContext();
        if (context != null && !"guardianSet".equals(method) && !"guardianIn".equals(method)) {
            GuardianJobService.arm(context);
            GuardianService.start(context);
        }
        if ("version".equals(method)) {
            result.putInt("protocol", 1);
            result.putInt("picture", 1);
            // 版本由清单决定，电脑端据此判断要不要提示更新；读不到时返回 0，界面按旧版处理。
            Context app = getContext();
            if (app != null) {
                try {
                    PackageInfo info = app.getPackageManager().getPackageInfo(app.getPackageName(), 0);
                    result.putInt("versionCode", (int) info.getLongVersionCode());
                    result.putString("versionName", info.versionName);
                } catch (Exception unknown) {
                    result.putInt("versionCode", 0);
                }
            }
            return result;
        }
        // The guardian is plain application code, so it runs without switching identity.
        if ("guardian".equals(method) && context != null) {
            result.putString("status", AdbKeepAlive.status(context));
            result.putString("history", AdbKeepAlive.history(context));
            result.putString("config", AdbKeepAlive.configuration(context));
            return result;
        }
        if ("guardianSet".equals(method) && context != null) {
            synchronized (GuardianJobService.class) {
                result.putString("status", AdbKeepAlive.configure(context, key));
                if (AdbKeepAlive.enabled(context)) GuardianJobService.arm(context);
                else GuardianJobService.stop(context);
            }
            return result;
        }
        if ("guardianNow".equals(method) && context != null) {
            result.putString("status", AdbKeepAlive.check(context));
            return result;
        }
        if ("guardianProbe".equals(method) && context != null) {
            result.putString("status", AdbKeepAlive.probe(context));
            return result;
        }
        if ("guardianIn".equals(method) && context != null) {
            int seconds = 60;
            try { seconds = Integer.parseInt(key == null ? "" : key.trim()); } catch (NumberFormatException ignored) { }
            seconds = Math.max(AdbKeepAlive.MIN_INTERVAL, Math.min(AdbKeepAlive.MAX_INTERVAL, seconds));
            boolean scheduled = GuardianJobService.armNext(context, 0, seconds * 1000L);
            result.putString("status", scheduled ? "scheduled=" + seconds : "skipped");
            return result;
        }
        // Run SDK calls under the ordinary companion application's identity.
        long caller = Binder.clearCallingIdentity();
        try (ProcessDeadline deadline = ProcessDeadline.start(12)) {
            return PanelControl.call(context, method, key);
        } catch (ProcessDeadline.Busy busy) {
            result.putString("error", "busy");
            return result;
        } catch (ReflectiveOperationException | RuntimeException | LinkageError ex) {
            Throwable cause = ex.getCause() == null ? ex : ex.getCause();
            result.putString("error", cause.getClass().getSimpleName());
            return result;
        } finally { Binder.restoreCallingIdentity(caller); }
    }

    @Override public Cursor query(Uri u, String[] p, String s, String[] a, String o) { throw new UnsupportedOperationException(); }
    @Override public String getType(Uri u) { return null; }
    @Override public Uri insert(Uri u, ContentValues v) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri u, ContentValues v, String s, String[] a) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri u, String s, String[] a) { throw new UnsupportedOperationException(); }
}
