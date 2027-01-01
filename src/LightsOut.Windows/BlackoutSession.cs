using System.ComponentModel;
using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public sealed partial class BlackoutSession : IDisposable
{
    public const string RestoreShortcut = "Ctrl+F10";
    public const string UnlockShortcut = "Ctrl+F9";
    private const uint ModControl = 0x0002, ModNoRepeat = 0x4000, VkF9 = 0x78, VkF10 = 0x79;
    private const uint Refresh = 0x8001, ChangePause = 0x8002, Shutdown = 0x8003;
    private const nuint RetryTimer = 1, UnlockTimer = 2, StackTimer = 3, StartupTimer = 4;
    private uint startupDelay = 90;
    private readonly SessionRecord record;
    private readonly bool shrink;
    private readonly bool limitCursor;
    private readonly bool directUnlock;
    private readonly string cursorFile;
    private readonly Action<string> stop;
    private readonly OverlayNative.WindowProc procedure;
    private readonly OverlayNative.WinEventProc events;
    private readonly List<nint> hooks = [];
    private readonly IPeripheralSurface surface;
    private readonly SurfaceMotion motion;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource activation = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private nint receiver;
    private volatile bool paused;
    private volatile bool disposeRequested;
    private bool locked, suspended, activated, stopping, retryPending;
    private int refreshQueued;
    private bool displayVerified, seenForeground;
    private nint taskbarShowHook;
    private uint shellPid;
    private bool managingTaskbar, taskbarChanged;
    private volatile string state = "正在应用窗口布局";
    internal const uint ActivateSession = 0x8004;
    public string State => state;
    public bool Paused => paused;
    public bool RestoredFromGame { get; private set; }
    public Task Ready => ready.Task;

    public BlackoutSession(SessionRecord record, bool shrink, bool limitCursor, string cursorFile, Action<string> stop,
        bool directUnlock = false)
    {
        if (directUnlock && record.UseThumbnail)
            throw new ArgumentException("菜单解锁仅适用于直接调整窗口大小。");
        this.record = record;
        this.shrink = shrink;
        this.directUnlock = directUnlock;
        this.limitCursor = limitCursor && !record.UseThumbnail;
        var game = (nint)record.Original.Identity.Handle;
        surface = record.UseThumbnail ? new ThumbnailSurface(game) : new BlackoutSurface(game);
        motion = new SurfaceMotion(record);
        this.cursorFile = cursorFile;
        this.stop = stop;
        procedure = HandleMessage;
        events = HandleEvent;
        thread = new Thread(MessageLoop) { IsBackground = true, Name = "LightsOut window events" };
        thread.Start();
    }

    public Task ActivateAsync() { Post(ActivateSession); return activation.Task; }
    public void Toggle()
    {
        if (shrink) throw new InvalidOperationException("精简模式只提供恢复并退出。");
        if (NativeMethods.SendMessageTimeout(receiver, ChangePause, 0, 0, 2, 2000, out _) == 0)
            throw new InvalidOperationException("关灯窗口未响应暂停请求。");
    }

    private void Post(uint message)
    {
        if (receiver == 0 || !OverlayNative.PostMessageW(receiver, message, 0, 0))
            throw new InvalidOperationException("关灯会话已关闭。");
    }

    private void MessageLoop()
    {
        var instance = OverlayNative.GetModuleHandle(null);
        var wc = new OverlayNative.WindowClass { Size = (uint)Marshal.SizeOf<OverlayNative.WindowClass>(),
            Instance = instance, Procedure = procedure, ClassName = "LightsOut.SessionEvents" };
        try
        {
            DesktopCatalog.EnsurePhysicalCoordinates();
            DesktopCatalog.Check(OverlayNative.RegisterClassEx(ref wc) != 0, "注册关灯窗口");
            receiver = OverlayNative.CreateWindowEx(0x80, wc.ClassName, "", 0x80000000,
                0, 0, 0, 0, 0, 0, instance, 0);
            DesktopCatalog.Check(receiver != 0, "创建会话窗口");
            if (!OverlayNative.RegisterHotKey(receiver, 1, ModControl | ModNoRepeat, VkF10))
                throw new InvalidOperationException($"恢复快捷键 {RestoreShortcut} 被占用，请释放后再应用。");
            // 在调整窗口前报告按键冲突。正式注册仅持续到游戏失去焦点。
            SetUnlockShortcut(true);
            SetUnlockShortcut(false);
            if (!shrink && !OverlayNative.RegisterHotKey(receiver, 2, 0x4007, 0x7a))
                throw new InvalidOperationException("暂停键 Ctrl+Alt+Shift+F11 被占用，请释放快捷键后再应用。");
            DesktopCatalog.Check(OverlayNative.WTSRegisterSessionNotification(receiver, 0), "订阅锁屏事件");
            Hook(3, 3, 0); // EVENT_SYSTEM_FOREGROUND
            var pid = (uint)record.Original.Identity.ProcessId;
            Hook(0x16, 0x17, pid); // minimize start/end
            Hook(0x8001, 0x8003, pid); // destroy, show, hide
            Hook(0x800b, 0x800b, pid); // location change
            InstallTray();
            BindTaskbarEvents();
            // 此时设置界面通常还在前台。先在隐藏窗口上检查 DWM，失败时能直接把错误交还给设置界面。
            if (surface is ThumbnailSurface thumbnail)
                thumbnail.Prepare(record.Display.Bounds, record.Layout.ClientArea);
            ready.TrySetResult();
            if (disposeRequested) return;
            int result;
            while ((result = OverlayNative.GetMessage(out var msg, 0, 0, 0)) > 0)
            {
                OverlayNative.TranslateMessage(ref msg);
                OverlayNative.DispatchMessage(ref msg);
            }
            if (result < 0) throw new Win32Exception();
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
            End(ex.Message);
        }
        finally
        {
            stopping = true;
            try { Hide(); } catch (Exception ex) { stop(ex.Message); }
            RemoveTray();
            foreach (var hook in hooks) OverlayNative.UnhookWinEvent(hook);
            if (taskbarShowHook != 0) OverlayNative.UnhookWinEvent(taskbarShowHook);
            surface.Dispose();
            if (receiver != 0)
            {
                OverlayNative.WTSUnRegisterSessionNotification(receiver);
                OverlayNative.UnregisterHotKey(receiver, 1);
                OverlayNative.UnregisterHotKey(receiver, 2);
                OverlayNative.DestroyWindow(receiver);
                receiver = 0;
            }
            OverlayNative.UnregisterClass(wc.ClassName, instance);
        }
    }

    private void Hook(uint first, uint last, uint pid)
    {
        var hook = OverlayNative.SetWinEventHook(first, last, 0, events, pid, 0, 2); // OUTOFCONTEXT | SKIPOWNPROCESS
        DesktopCatalog.Check(hook != 0, "订阅窗口变化");
        hooks.Add(hook);
    }

    private void HandleEvent(nint hook, uint evt, nint window, int obj, int child, uint tid, uint time)
    {
        if (stopping || disposeRequested || !activated) return;
        // 即使快速切出又切回导致两次前台变化合并，也不能自动续开菜单解锁。
        if (evt == 3)
        {
            if (window != (nint)record.Original.Identity.Handle) SetUnlockShortcut(false);
            // 开始菜单收起动画和游戏激活可能晚于前台事件；合并快速切换后再校正一次层级。
            OverlayNative.SetTimer(receiver, StackTimer, 220, 0);
        }
        if (hook == taskbarShowHook)
        {
            if (evt != 0x8002 || obj != 0 || child != 0 || !TaskbarVisibility.IsTaskbar(window)) return;
            TaskbarVisibility.ConfirmShown(window, record.WindowTag + ".Taskbar");
            taskbarChanged = true;
        }
        else if (evt != 3 && (window != (nint)record.Original.Identity.Handle || (evt >= 0x8000 && (obj != 0 || child != 0)))) return;
        if (Interlocked.Exchange(ref refreshQueued, 1) == 0)
            OverlayNative.PostMessageW(receiver, Refresh, 0, 0);
    }

    private void BindTaskbarEvents()
    {
        if (taskbarShowHook != 0) OverlayNative.UnhookWinEvent(taskbarShowHook);
        taskbarShowHook = 0;
        shellPid = TaskbarVisibility.ShellProcessId();
        if (shellPid != 0)
        {
            taskbarShowHook = OverlayNative.SetWinEventHook(0x8002, 0x8002, 0, events, shellPid, 0, 2); // EVENT_OBJECT_SHOW
            DesktopCatalog.Check(taskbarShowHook != 0, "订阅任务栏显示事件");
        }
        taskbarChanged = true;
    }

    private nint HandleMessage(nint w, uint msg, nuint wp, nint lp)
    {
        try
        {
            if (msg == Shutdown)
            {
                stopping = true;
                try { Hide(); } finally { OverlayNative.PostQuitMessage(0); }
                return 0;
            }
            if (stopping || disposeRequested) return OverlayNative.DefWindowProc(w, msg, wp, lp);
            bool handled = false;
            ProcessTrayMessage(msg, wp, lp, ref handled);
            if (handled) return 0;
            switch (msg)
            {
                case ActivateSession:
                    activated = true;
                    Reconcile();
                    if (!stopping)
                    {
                        // 游戏已在前台时，启动器退出或窗口重新置顶未必产生新的前台事件。
                        if (shrink) OverlayNative.SetTimer(receiver, StartupTimer, startupDelay, 0);
                        activation.TrySetResult();
                    }
                    break;
                case Refresh: Interlocked.Exchange(ref refreshQueued, 0); Reconcile(); break;
                case ChangePause: if (activated && !shrink) { paused = !paused; Reconcile(); } break;
                case 0x312: // WM_HOTKEY
                    if (wp == 1)
                    {
                        RestoredFromGame = OverlayNative.GetForegroundWindow() == (nint)record.Original.Identity.Handle;
                        if (seenForeground && displayVerified && !paused && !locked && !suspended)
                            motion.PlayRestore();
                        End("已使用紧急恢复键");
                    }
                    else if (wp == 2 && !shrink) Post(ChangePause);
                    else if (wp == 3 && unlockShortcutRegistered && activated) ToggleMenuUnlock();
                    break;
                case 0x219: // WM_DEVICECHANGE may replace the monitor without changing its bounds.
                    displayVerified = false;
                    Reconcile();
                    break;
                case 0x7e: case 0x2e0: End("显示布局已变化，请重新选择显示器"); break;
                case 0x2b1:
                    if (wp == 7 || wp == 8) { locked = wp == 7; Reconcile(); }
                    break;
                case 0x218:
                    if (wp == 4) suspended = true;
                    if (wp is 7 or 18) suspended = false;
                    Reconcile();
                    return 1;
                case 0x113 when wp == RetryTimer:
                    OverlayNative.KillTimer(w, RetryTimer);
                    retryPending = false;
                    Reconcile(finalCheck: true);
                    break;
                case 0x113 when wp == UnlockTimer:
                    RefreshMenuUnlock();
                    break;
                case 0x113 when wp == StackTimer:
                    OverlayNative.KillTimer(w, StackTimer);
                    Reconcile();
                    break;
                case 0x113 when wp == StartupTimer:
                    OverlayNative.KillTimer(w, StartupTimer);
                    Reconcile();
                    // 只在启动交接的前 2.8 秒内复查五次，随后完全由窗口事件驱动。
                    startupDelay *= 2;
                    if (!stopping && startupDelay <= 1440)
                        OverlayNative.SetTimer(w, StartupTimer, startupDelay, 0);
                    break;
                default: return OverlayNative.DefWindowProc(w, msg, wp, lp);
            }
        }
        catch (Exception ex) { End(ex.Message); }
        return 0;
    }

    private void Reconcile(bool finalCheck = false)
    {
        if (!activated) return;
        var hwnd = (nint)record.Original.Identity.Handle;
        if (!DesktopCatalog.Matches(record.Original.Identity) || NativeMethods.GetProp(hwnd, record.WindowTag) != 1)
        { End("原游戏窗口已关闭或重建"); return; }
        var foreground = OverlayNative.GetForegroundWindow() == hwnd;
        // 按尺寸启动时，即使设置页尚未退场，也可先在游戏所在层铺好黑边。
        // 获取焦点前不置顶、不隐藏任务栏，也不接管输入。
        bool prepareBehindSettings = shrink && record.PositionOnly && !record.UseThumbnail;
        if (paused || locked || suspended || !NativeMethods.IsWindowVisible(hwnd)
            || (!foreground && ((!seenForeground && !prepareBehindSettings) ||
                (NativeMethods.DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0))))
        {
            Hide();
            state = paused ? "已手动暂停" : "等待游戏回到前台";
            return;
        }
        // 部分游戏切出会最小化或暂时保留置顶标志。此时只留最底层黑底，不挡住其他应用。
        if (NativeMethods.IsIconic(hwnd) || (!foreground && BlackoutSurface.Topmost(hwnd)))
        {
            ReleaseForeground();
            if (seenForeground || prepareBehindSettings) surface.ShowBackground(record.Display.Bounds);
            state = "已切出游戏 · 保留黑底";
            return;
        }
        var expected = WindowController.ExpectedClientArea(record);
        if (DesktopCatalog.ClientArea(hwnd) != expected)
        {
            if (!foreground)
            {
                ReleaseForeground();
                surface.ShowBackground(record.Display.Bounds);
                return;
            }
            Hide();
            if (finalCheck) { End("游戏更改了客户区，已停止关灯"); return; }
            if (!retryPending)
            {
                retryPending = OverlayNative.SetTimer(receiver, RetryTimer, 220, 0) != 0;
                if (!retryPending) End("窗口尺寸已变化");
            }
            return;
        }
        if (!displayVerified)
        {
            if (!DesktopCatalog.Displays().Any(d => d.DeviceId == record.Display.DeviceId && d.Bounds == record.Display.Bounds))
            { End("目标显示器已变化"); return; }
            displayVerified = true;
        }
        if (!foreground)
        {
            ReleaseForeground();
            surface.Show(record.Display.Bounds, record.Layout.ClientArea, false);
            state = "已切出游戏 · 保留黑边";
            return;
        }
        surface.Show(record.Display.Bounds, record.Layout.ClientArea, true);
        seenForeground = true;
        if (!managingTaskbar || taskbarChanged)
        {
            managingTaskbar = true;
            taskbarChanged = false;
            TaskbarVisibility.HideOnGameMonitor(record, shellPid);
        }
        ApplyInput();
        motion.ShowForeground();
        state = record.UseThumbnail ? "关灯中 · 原画面缩放" : menuUnlocked ? "关灯中 · 鼠标解锁中" : "关灯中";
    }

    private void Hide()
    {
        displayVerified = false;
        surface.Hide();
        ReleaseForeground();
    }

    private void ReleaseForeground()
    {
        motion.LeaveForeground();
        SetUnlockShortcut(false);
        try
        {
            if (managingTaskbar)
            {
                TaskbarVisibility.RestoreOwned(record);
                managingTaskbar = false;
            }
        }
        finally { ReleaseInput(); }
    }
    private void End(string message)
    {
        if (stopping) return;
        stopping = true;
        state = message;
        activation.TrySetException(new InvalidOperationException(message));
        try { Hide(); } catch (Exception ex) { message += " · " + ex.Message; }
        stop(message);
    }

    partial void InstallTray();
    partial void RemoveTray();
    partial void ProcessTrayMessage(uint msg, nuint wp, nint lp, ref bool handled);
    partial void ApplyInput();
    partial void ReleaseInput();

    public void Dispose()
    {
        disposeRequested = true;
        var window = receiver;
        if (window != 0)
        {
            OverlayNative.PostMessageW(window, 0x001f, 0, 0); // WM_CANCELMODE closes a tracking tray menu.
            OverlayNative.PostMessageW(window, Shutdown, 0, 0);
        }
        if (!thread.Join(TimeSpan.FromSeconds(5)))
            throw new TimeoutException("关灯消息线程未能及时退出。");
    }
}
