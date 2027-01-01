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
            throw new InvalidOperationException("检测到置顶全屏窗口，请先退出独占全屏或取消置顶。");
        return snapshot;
    }

    // 窗口样式会随焦点改变。以客户区的物理范围为准，包括仍带有 WS_CAPTION 的原生分辨率窗口。
    public static (bool UseThumbnail, string? Error) PlanScaling(PixelRect source, PixelRect monitor, PixelRect target,
        IEnumerable<DisplayInfo> displays, WindowScaling scaling = WindowScaling.Auto)
    {
        if (scaling == WindowScaling.PositionOnly && (source.Width != target.Width || source.Height != target.Height))
            return (false, $"游戏窗口现在是 {source.Width} × {source.Height}，和选定的 {target.Width} × {target.Height} 不一致，已停止调整。");
        if (source != monitor && displays.Any(d => d.Bounds == source))
            return (false, "请在游戏所在的显示器上缩放。");
        // 窗口化启动时，标题栏可能让桌面分辨率的客户区偏移。只平移使其铺满同一屏幕。
        var desktopSize = source.Width == monitor.Width && source.Height == monitor.Height &&
            Math.Abs((long)source.X - monitor.X) * 2 < monitor.Width &&
            Math.Abs((long)source.Y - monitor.Y) * 2 < monitor.Height;
        if (scaling == WindowScaling.ThumbnailOnly)
        {
            // 重新选择同宽高比预设时也可保留已经启动的窗口，鼠标输入仍由原客户区接收。
            var visible = !source.IsEmpty && source.X >= monitor.X && source.Y >= monitor.Y &&
                source.Right <= monitor.Right && source.Bottom <= monitor.Bottom;
            if (!desktopSize && !visible) return (false, "请把游戏窗口完整移到所选屏幕上，再缩放画面。");
        }
        else if (!desktopSize || scaling == WindowScaling.DirectUnlock || target == monitor) return (false, null);

        // DWM 只缩放已有画面，不能让游戏重新布局。允许按宽或高取整造成的亚像素误差。
        var ratio = new AspectRatio(source.Width, source.Height);
        if (ratio.HeightFor(target.Width) != target.Height && ratio.WidthFor(target.Height) != target.Width)
            return (false, $"游戏画面的比例是 {ratio.Reduced()}。请选择相同比例的尺寸，避免画面被拉伸。");
        return (true, null);
    }

    internal static PixelRect ExpectedClientArea(SessionRecord session)
    {
        if (!session.UseThumbnail) return session.Layout.ClientArea;
        var original = session.Original.ClientArea;
        var screen = session.Display.Bounds;
        return original.Width == screen.Width && original.Height == screen.Height ? screen : original;
    }

    public static bool IsForeground(long handle) => OverlayNative.GetForegroundWindow() == (nint)handle;

    // 由仍在前台的设置进程交接焦点。验证实际前台窗口，用户切走时立即停止。
    public static async Task FocusGameAsync(WindowIdentity game, CancellationToken token)
    {
        var hwnd = (nint)game.Handle;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) await Task.Delay(60 * attempt, token);
            var current = OverlayNative.GetForegroundWindow();
            if (current == hwnd || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd) ||
                !DesktopCatalog.Matches(game)) return;
            NativeMethods.GetWindowThreadProcessId(current, out var pid);
            if (current != 0 && pid != Environment.ProcessId && pid != game.ProcessId &&
                current != NativeMethods.GetShellWindow()) return;
            NativeMethods.SetForegroundWindow(hwnd);
            if (IsForeground(game.Handle)) return;
        }
    }

    // These methods execute only inside a time-bounded child process. Some foreign-window
    // operations can synchronously call a hung application's window procedure.
    public static async Task<OperationResult> ApplyAsync(SessionRecord session, Action armRecovery)
    {
        var hwnd = (nint)session.Original.Identity.Handle;
        Validate(session, requireTag: false);
        EnsureDisplay(session);
        EnsureResponding(hwnd);
        if (DesktopCatalog.ClientArea(hwnd) != session.Original.ClientArea)
            throw new InvalidOperationException("读取后游戏窗口位置或尺寸已变化，请重新应用。");
        var requested = ExpectedClientArea(session);
        var source = session.Original.ClientArea;
        if (session.UseThumbnail && source != requested && !session.PositionOnly)
            throw new InvalidOperationException("游戏窗口已变化，请重新选择窗口。");
        if (session.PositionOnly && (source.Width != requested.Width || source.Height != requested.Height))
            throw new InvalidOperationException("游戏窗口大小已经变化，请重新应用。");
        if (session.PositionOnly && source != requested && NativeMethods.IsZoomed(hwnd))
            throw new InvalidOperationException("游戏窗口已最大化，请先还原窗口再试。");
        DesktopCatalog.Check(NativeMethods.SetProp(hwnd, session.WindowTag, 1), "设置会话身份标记");
        Validate(session, requireTag: true);
        // 已对齐时无需改动游戏窗口，恢复时只移除标记。
        if (source == requested)
            return new OperationResult(true, session.UseThumbnail ? "保留原窗口，使用 DWM 缩放画面。" : "窗口已位于目标区域。",
                session.Original.ClientArea);
        armRecovery(); // Persist before any placement change.
        if (!session.PositionOnly && NativeMethods.IsZoomed(hwnd))
        {
            NativeMethods.ShowWindowAsync(hwnd, 9); // SW_RESTORE
            for (var i = 0; i < 15 && NativeMethods.IsZoomed(hwnd); i++) await Task.Delay(40);
            if (NativeMethods.IsZoomed(hwnd)) throw new InvalidOperationException("游戏拒绝从最大化状态还原。");
        }
        Validate(session, requireTag: true);
        // 不修改窗口样式。实测《赛博朋克 2077》一旦失去 WS_CAPTION 就会把自己当成无边框全屏，
        // 主动加上 WS_EX_TOPMOST，并改用「屏幕原点 + 缩放前的旧尺寸」限制鼠标，菜单光标因此点不到窗口底部。
        // 边框由黑边窗口盖住，下面的补偿循环会自动把外框修正到客户区正好落在请求矩形上。

        // 只移动时预先补偿标题栏与边框。不能先将外框设为目标尺寸，哪怕只持续一帧。
        var outer = session.PositionOnly ? session.Original.WindowArea with
        {
            X = checked(session.Original.WindowArea.X + requested.X - source.X),
            Y = checked(session.Original.WindowArea.Y + requested.Y - source.Y)
        } : requested;
        var flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder |
            NativeMethods.SwpAsync | (session.PositionOnly ? NativeMethods.SwpNoSize : NativeMethods.SwpFrameChanged);
        PixelRect actual = default;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Validate(session, requireTag: true);
            EnsureDisplay(session);
            DesktopCatalog.Check(NativeMethods.SetWindowPos(hwnd, 0, outer.X, outer.Y, outer.Width, outer.Height, flags),
                session.PositionOnly ? "移动游戏窗口" : "调整客户区");
            // Finite stabilization window, never a resident correction loop.
            var stable = 0;
            for (var sample = 0; sample < 12; sample++)
            {
                await Task.Delay(50);
                Validate(session, requireTag: true);
                EnsureDisplay(session);
                actual = DesktopCatalog.ClientArea(hwnd);
                if (session.PositionOnly && (actual.Width != requested.Width || actual.Height != requested.Height))
                    return new OperationResult(false, $"游戏客户区已变为 {actual}，停止定位并恢复原位置。", actual);
                stable = actual == requested ? stable + 1 : 0;
                if (stable >= 5)
                    return new OperationResult(true, session.PositionOnly ? "已按游戏原尺寸定位窗口。" :
                        "窗口布局已应用；游戏内部输出、HDR 与 VRR 由你亲自确认。", actual);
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
        // WINDOWPLACEMENT uses workspace coordinates: never feed these to SetWindowPos.
        var saved = original.Placement;
        if (session.PositionOnly)
        {
            // 若游戏在会话中切换了分辨率或最小化，只恢复原来的左上角，保留游戏当前尺寸与显示状态。
            var now = new NativeMethods.WindowPlacement { Length = (uint)Marshal.SizeOf<NativeMethods.WindowPlacement>() };
            DesktopCatalog.Check(NativeMethods.GetWindowPlacement(hwnd, ref now), "读取游戏当前窗口位置");
            var normal = DesktopCatalog.ToRect(now.NormalPosition);
            saved = new PlacementSnapshot(now.Flags, now.ShowCommand,
                new PixelPoint(now.MinPosition.X, now.MinPosition.Y), new PixelPoint(now.MaxPosition.X, now.MaxPosition.Y),
                normal with { X = saved.NormalPosition.X, Y = saved.NormalPosition.Y });
        }
        else
        {
            DesktopCatalog.Check(NativeMethods.SetWindowPos(hwnd, 0, 0, 0, 0, 0,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoMove | NativeMethods.SwpNoSize |
                NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged | NativeMethods.SwpAsync), "刷新窗口边框");
        }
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
