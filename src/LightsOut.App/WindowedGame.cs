using System.Diagnostics;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.App;

internal static class WindowedGame
{
    internal static string? ExistingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).StartsWith("LightsOut.", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;
        var full = Path.GetFullPath(path);
        return full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)
            ? null : full;
    }

    internal static bool ValidPath(string? path) => ExistingPath(path) != null;

    private static string Executable(WindowInfo selected)
    {
        using var game = Process.GetProcessById(selected.Identity.ProcessId);
        if (!DesktopCatalog.Matches(selected.Identity) || game.StartTime.ToUniversalTime().Ticks != selected.Identity.ProcessStartUtcTicks)
            throw new InvalidOperationException("窗口已变化，请重新选择游戏。");
        return Executable(game);
    }

    // 刷新列表时有些程序可能已经退出或不允许读路径，不能影响其他窗口的选择。
    internal static string? PreviewPath(WindowInfo window)
    {
        try { return Executable(window); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    private static string Executable(Process game)
    {
        var path = game.MainModule?.FileName;
        if (!ValidPath(path)) throw new InvalidOperationException("无法确认游戏程序路径，已停止启动。");
        return path!;
    }

    // 进程只用于标注运行状态。未运行的游戏只要文件还在，就应当可以启动。
    internal static HashSet<string> RunningPaths(IReadOnlyList<string> history)
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (history.Count == 0) return running;
        var names = history.Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var current = Process.GetCurrentProcess();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (names.Contains(process.ProcessName) && process.SessionId == current.SessionId &&
                        !process.HasExited && process.MainModule?.FileName is { } path)
                        running.Add(path);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return running;
    }

    // 同一桌面会话中即使还没有可见主窗口，也不能再次启动游戏。
    internal static Process? FindRunning(string path)
    {
        using var current = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        Process? match = null;
        try
        {
            var candidates = processes.Where(p => !p.HasExited && p.SessionId == current.SessionId &&
                path.Equals(Executable(p), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length > 1) throw new InvalidOperationException("这个游戏打开了多个实例。请切到「只缩放画面」并选择其中一个窗口。");
            return match = candidates.SingleOrDefault();
        }
        finally
        {
            foreach (var process in processes)
                if (process != match) process.Dispose();
        }
    }

    internal static WindowInfo? MainWindowOf(Process game)
    {
        game.Refresh();
        var handle = game.MainWindowHandle.ToInt64();
        if (handle == 0) return null;
        var started = game.StartTime.ToUniversalTime().Ticks;
        return DesktopCatalog.Windows(game.Id).FirstOrDefault(w => w.Identity.Handle == handle &&
            w.Identity.ProcessStartUtcTicks == started &&
            w.Identity.ClassName != "#32770" && !w.IsMinimized && !w.ClientArea.IsEmpty);
    }

    internal static WindowInfo RefreshWindow(WindowInfo previous)
    {
        using var game = Process.GetProcessById(previous.Identity.ProcessId);
        if (game.StartTime.ToUniversalTime().Ticks != previous.Identity.ProcessStartUtcTicks || MainWindowOf(game) is not { } current)
            throw new InvalidOperationException("游戏窗口已关闭或暂不可用，未应用关灯。");
        return current;
    }

    internal static bool GameControlsFrame(string path) =>
        Path.GetDirectoryName(path)!.EndsWith(@"\Binaries\Win64", StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileName(path).EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase);

    private static string Arguments(string path, PixelRect target, bool preferBorderless)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (File.Exists(Path.Combine(directory, "UnityPlayer.dll")))
            return FormattableString.Invariant($"-screen-fullscreen 0 -screen-width {target.Width} -screen-height {target.Height}") +
                (preferBorderless ? " -popupwindow" : "");
        // Unreal 的窗口边框由游戏项目决定。保留窗口化参数，避免全屏模式忽略宽高。
        if (GameControlsFrame(path))
            return FormattableString.Invariant($"-windowed -ResX={target.Width} -ResY={target.Height}");
        // 启动时只指定一种显示模式。
        var mode = preferBorderless ? "-borderless" : "-windowed";
        return FormattableString.Invariant($"{mode} -width {target.Width} -height {target.Height}");
    }

    // 先确认能取得桌面的 Shell，再允许请求重启。避免游戏继承设置界面的管理员令牌。
    internal static Action PrepareLaunch(string path, PixelRect target, bool preferBorderless)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        object location = 0;
        object? root = null;
        dynamic desktop = shell.Windows().FindWindowSW(ref location, ref root, 8, out int hwnd, 1); // SWC_DESKTOP, SWFO_NEEDDISPATCH
        if (hwnd == 0 || desktop is null)
            throw new InvalidOperationException("无法连接 Windows 桌面，已停止启动。");
        dynamic explorer = desktop.Document.Application ??
            throw new InvalidOperationException("无法通过 Windows 桌面启动游戏。");
        var arguments = Arguments(path, target, preferBorderless);
        return () =>
        {
            if (!ValidPath(path)) throw new FileNotFoundException("找不到游戏，请重新选择游戏文件。");
            using var existing = FindRunning(path);
            if (existing != null) throw new InvalidOperationException("游戏已在运行，已取消重复启动。");
            explorer.ShellExecute(path, arguments, Path.GetDirectoryName(path), "open", 1);
        };
    }

    internal static async Task RequestExitAsync(Process game, WindowInfo original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (game.HasExited) return;
        if (MainWindowOf(game)?.Identity != original.Identity || !DesktopCatalog.Matches(original.Identity) ||
            !game.CloseMainWindow())
            throw new InvalidOperationException("无法确认或关闭原游戏窗口，已取消重启。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try { await game.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("游戏未在 60 秒内退出。没有强制结束进程，也没有启动第二个游戏。");
        }
    }

    internal static async Task<WindowInfo> WaitForWindowAsync(string path, PixelRect target, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        Process? game = null;
        WindowInfo? previous = null;
        var since = TimeSpan.Zero;
        int probeMs = 400;
        try
        {
            while (timer.Elapsed < TimeSpan.FromSeconds(90))
            {
                await Task.Delay(probeMs, token);
                if (game == null)
                {
                    game = FindRunning(path);
                    if (game == null) continue;
                }
                if (game.HasExited) throw new InvalidOperationException("游戏在创建稳定窗口前退出，未应用关灯。");
                var window = MainWindowOf(game);
                bool matches = window != null && window.ClientArea.Width == target.Width && window.ClientArea.Height == target.Height;
                probeMs = matches ? 120 : 400;
                if (window == null || previous?.Identity != window.Identity || previous.ClientArea != window.ClientArea ||
                    previous.IsFullscreen != window.IsFullscreen || previous.IsMaximized != window.IsMaximized)
                {
                    previous = window;
                    since = timer.Elapsed;
                    continue;
                }
                // 启动画面可能先使用桌面尺寸，给引擎留出重建窗口和切换分辨率的时间。
                int settleMs = matches ? 2_000 : 10_000;
                if (matches && !window.IsFullscreen && WindowController.IsForeground(window.Identity.Handle))
                    settleMs = 360;
                if (timer.Elapsed - since >= TimeSpan.FromMilliseconds(settleMs)) return window;
            }
            throw new TimeoutException("90 秒内未检测到游戏主窗口。若游戏使用独立启动器，请直接选择已运行的游戏窗口。");
        }
        finally { game?.Dispose(); }
    }
}
