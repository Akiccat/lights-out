using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public static class WindowController
{
    public static WindowSnapshot Capture(long handle, int expectedPid, long? expectedStart)
    {
        var hwnd = (nint)handle;
        var identity = DesktopCatalog.Identify(hwnd);
        if (identity.ProcessId != expectedPid || (expectedStart.HasValue && identity.ProcessStartUtcTicks != expectedStart.Value))
            throw new InvalidOperationException("窗口身份已变化，请刷新窗口列表后重新选择。");
        if (identity.ProcessId == Environment.ProcessId || DesktopCatalog.IsShell(identity)
            || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindow(hwnd, 4) != 0)
            throw new InvalidOperationException("请选择可见、独立的游戏主窗口。");
        var style = DesktopCatalog.ReadStyle(hwnd, NativeMethods.GwlStyle);
        var extended = DesktopCatalog.ReadStyle(hwnd, NativeMethods.GwlExStyle);
        if ((style & NativeMethods.WsChild) != 0 || NativeMethods.IsIconic(hwnd))
            throw new InvalidOperationException("请选择已还原且可见的游戏主窗口，不能使用最小化或子窗口。");
        EnsureResponding(hwnd);
        DesktopCatalog.Check(NativeMethods.GetWindowRect(hwnd, out var rect), "读取窗口位置");
        var placement = new NativeMethods.WindowPlacement { Length = (uint)Marshal.SizeOf<NativeMethods.WindowPlacement>() };
        DesktopCatalog.Check(NativeMethods.GetWindowPlacement(hwnd, ref placement), "读取窗口恢复状态");
        var snapshot = new WindowSnapshot(identity, style, extended, DesktopCatalog.ToRect(rect), DesktopCatalog.ClientArea(hwnd),
            new PlacementSnapshot(placement.Flags, placement.ShowCommand,
                new PixelPoint(placement.MinPosition.X, placement.MinPosition.Y),
                new PixelPoint(placement.MaxPosition.X, placement.MaxPosition.Y), DesktopCatalog.ToRect(placement.NormalPosition)),
            (extended & NativeMethods.ExTopmost) != 0);
        if (snapshot.ClientArea.IsEmpty || !DesktopCatalog.Matches(identity))
            throw new InvalidOperationException("读取期间窗口发生变化，请重试。");
        if (DesktopCatalog.IsFullscreen(style, extended, snapshot.ClientArea))
            throw new InvalidOperationException("游戏处于全屏或无边框全屏，请先在游戏内切换为「窗口化」模式（带标题栏）后再应用关灯。");
        return snapshot;
    }

    /// <summary>
    /// 应用成功后设置界面会关闭；关闭前由仍在前台的设置进程把游戏切回前台，
    /// 会话进程收到前台变化事件后立刻显示黑边，不必再等用户点一下游戏画面。
    /// </summary>
    public static bool BringToForeground(long handle)
    {
        var hwnd = (nint)handle;
        return NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd) && NativeMethods.SetForegroundWindow(hwnd);
    }

    // These methods execute only inside a time-bounded child process. Some foreign-window
    // operations can synchronously call a hung application's window procedure.
    public static async Task<OperationResult> ApplyAsync(SessionRecord session, Action armRecovery)
    {
        var hwnd = (nint)session.Original.Identity.Handle;
        Validate(session, requireTag: false);
        EnsureDisplay(session);
        EnsureResponding(hwnd);
        DesktopCatalog.Check(NativeMethods.SetProp(hwnd, session.WindowTag, 1), "设置会话身份标记");
        Validate(session, requireTag: true);
        armRecovery(); // Persist before any placement change.
        if (NativeMethods.IsZoomed(hwnd))
        {
            NativeMethods.ShowWindowAsync(hwnd, 9); // SW_RESTORE
            for (var i = 0; i < 15 && NativeMethods.IsZoomed(hwnd); i++) await Task.Delay(40);
            if (NativeMethods.IsZoomed(hwnd)) throw new InvalidOperationException("游戏拒绝从最大化状态还原。");
        }
        Validate(session, requireTag: true);
        // 不修改窗口样式。实测《赛博朋克 2077》一旦失去 WS_CAPTION 就会把自己当成无边框全屏，
        // 主动加上 WS_EX_TOPMOST，并改用「屏幕原点 + 缩放前的旧尺寸」限制鼠标，菜单光标因此点不到窗口底部。
        // 边框由黑边窗口盖住，下面的补偿循环会自动把外框修正到客户区正好落在请求矩形上。

        var requested = session.Layout.ClientArea;
        var outer = requested;
        PixelRect actual = default;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Validate(session, requireTag: true);
            EnsureDisplay(session);
            DesktopCatalog.Check(NativeMethods.SetWindowPos(hwnd, 0, outer.X, outer.Y, outer.Width, outer.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder |
                NativeMethods.SwpFrameChanged | NativeMethods.SwpAsync), "调整客户区");
            // Finite stabilization window, never a resident correction loop.
            var stable = 0;
            for (var sample = 0; sample < 12; sample++)
            {
                await Task.Delay(50);
                Validate(session, requireTag: true);
                EnsureDisplay(session);
                actual = DesktopCatalog.ClientArea(hwnd);
                stable = actual == requested ? stable + 1 : 0;
                if (stable >= 5)
                    return new OperationResult(true, "窗口布局已应用；游戏内部输出、HDR 与 VRR 由你亲自确认。", actual);
            }
            DesktopCatalog.Check(NativeMethods.GetWindowRect(hwnd, out var nativeOuter), "读取调整后的窗口位置");
            var currentOuter = DesktopCatalog.ToRect(nativeOuter);
            outer = new PixelRect(checked(currentOuter.X + requested.X - actual.X),
                checked(currentOuter.Y + requested.Y - actual.Y),
                checked(currentOuter.Width + requested.Width - actual.Width),
                checked(currentOuter.Height + requested.Height - actual.Height));
            if (outer.IsEmpty) break;
        }
        return new OperationResult(false, $"游戏未接受请求客户区 {requested}；实际为 {actual}。将恢复原窗口。", actual);
    }

    public static async Task<OperationResult> RestoreAsync(SessionRecord session, bool modificationStarted, Action disarmRecovery)
    {
        var hwnd = (nint)session.Original.Identity.Handle;
        if (!DesktopCatalog.Matches(session.Original.Identity))
            return new OperationResult(true, "原窗口已退出或身份已变化，未修改其他窗口。", TargetGone: true);
        if (!modificationStarted)
        {
            NativeMethods.RemoveProp(hwnd, session.WindowTag);
            return new OperationResult(true, "会话没有待恢复的窗口修改。");
        }
        if (NativeMethods.GetProp(hwnd, session.WindowTag) != 1)
            return new OperationResult(false, "会话标记已丢失，保留恢复记录。");

        EnsureResponding(hwnd);
        var original = session.Original;
        Validate(session, requireTag: true);
        // 应用阶段没有改过窗口样式，这里也不碰，避免覆盖游戏自己做的样式调整。
        DesktopCatalog.Check(NativeMethods.SetWindowPos(hwnd, 0, 0, 0, 0, 0,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoMove | NativeMethods.SwpNoSize |
            NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged | NativeMethods.SwpAsync), "刷新窗口边框");

        // WINDOWPLACEMENT uses workspace coordinates: never feed these to SetWindowPos.
        var saved = original.Placement;
        var placement = new NativeMethods.WindowPlacement
        {
            Length = (uint)Marshal.SizeOf<NativeMethods.WindowPlacement>(),
            Flags = saved.Flags | 4, // WPF_ASYNCWINDOWPLACEMENT
            ShowCommand = saved.ShowCommand,
            MinPosition = new NativeMethods.Point { X = saved.MinPosition.X, Y = saved.MinPosition.Y },
            MaxPosition = new NativeMethods.Point { X = saved.MaxPosition.X, Y = saved.MaxPosition.Y },
            NormalPosition = DesktopCatalog.FromRect(saved.NormalPosition)
        };
        Validate(session, requireTag: true);
        DesktopCatalog.Check(NativeMethods.SetWindowPlacement(hwnd, ref placement), "恢复窗口位置与显示状态");
        // M1 never changes Z order or ClipCursor, so it must not overwrite other programs' changes.
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(50);
            if (!DesktopCatalog.Matches(original.Identity))
                return new OperationResult(true, "恢复期间原窗口退出。", TargetGone: true);
            Validate(session, requireTag: true);
            var readback = new NativeMethods.WindowPlacement { Length = (uint)Marshal.SizeOf<NativeMethods.WindowPlacement>() };
            DesktopCatalog.Check(NativeMethods.GetWindowPlacement(hwnd, ref readback), "回读恢复状态");
            var normalMatches = DesktopCatalog.ToRect(readback.NormalPosition) == saved.NormalPosition;
            var monitors = DesktopCatalog.Displays();
            var originalAreaVisible = monitors.Any(d => Intersects(d.Bounds, original.WindowArea));
            var restoredAreaVisible = NativeMethods.GetWindowRect(hwnd, out var frame)
                && monitors.Any(d => Intersects(d.Bounds, DesktopCatalog.ToRect(frame)));
            // Windows may relocate an off-screen saved placement after a topology change.
            var stateMatches = readback.ShowCommand == saved.ShowCommand;
            if (stateMatches && (normalMatches || (!originalAreaVisible && restoredAreaVisible)))
            {
                var actual = DesktopCatalog.ClientArea(hwnd);
                disarmRecovery();
                NativeMethods.RemoveProp(hwnd, session.WindowTag);
                return new OperationResult(true, normalMatches ? "已恢复原窗口。" : "显示器范围已变化，已恢复到可用显示器。", actual);
            }
        }
        return new OperationResult(false, "已请求恢复，但游戏尚未接受原窗口状态；保留恢复记录供 recover 命令重试。", DesktopCatalog.ClientArea(hwnd));
    }

    private static bool Intersects(PixelRect first, PixelRect second) =>
        first.X < second.Right && second.X < first.Right && first.Y < second.Bottom && second.Y < first.Bottom;

    private static void Validate(SessionRecord session, bool requireTag)
    {
        if (!DesktopCatalog.Matches(session.Original.Identity)
            || (requireTag && NativeMethods.GetProp((nint)session.Original.Identity.Handle, session.WindowTag) != 1))
            throw new InvalidOperationException("窗口身份或会话标记已变化，停止操作。");
    }

    private static void EnsureDisplay(SessionRecord session)
    {
        if (!DesktopCatalog.Displays().Any(d => d.DeviceId == session.Display.DeviceId && d.Bounds == session.Display.Bounds))
            throw new InvalidOperationException("目标显示器或分辨率已变化，停止应用布局。");
    }

    private static void EnsureResponding(nint hwnd)
    {
        if (NativeMethods.SendMessageTimeout(hwnd, 0, 0, 0, 0x2 | 0x20, 300, out _) == 0)
            throw new InvalidOperationException("目标窗口没有响应或权限不足；未继续窗口操作。");
    }
}
