using System.ComponentModel;
using System.Diagnostics;
using LightsOut.Core;

namespace LightsOut.Windows;

/// <summary>
/// 重新打开设置界面。精简模式下应用成功后设置界面会退场，会话结束后由 Host 把它叫回来，
/// 否则按完 Ctrl+F10 就什么都不剩了。
/// </summary>
public static class SettingsLauncher
{
    private const string ReturnFromGame = "--return-from-game";

    public static void Open(int restoreGamePid = 0)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "LightsOut.App.exe");
        if (!File.Exists(executable))
        {
            var platform = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent?.Parent?.Name == "x64" ? "x64" : "";
            executable = Path.Combine(ProductPaths.Root, "src", "LightsOut.App", "bin", platform, "Release",
                "net10.0-windows10.0.26100.0", "win-x64", "LightsOut.App.exe");
        }
        if (!File.Exists(executable)) return;
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
            if (restoreGamePid > 0)
            {
                start.ArgumentList.Add(ReturnFromGame);
                start.ArgumentList.Add(restoreGamePid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            using var settings = Process.Start(start);
            if (settings != null && restoreGamePid > 0)
                NativeMethods.AllowSetForegroundWindow((uint)settings.Id);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC was dismissed. */ }
    }

    // 仅处理在游戏前台按 Ctrl+F10 的返回。游戏恢复窗口时可能比设置页晚一帧重排。
    public static async Task RaiseAfterRestoreAsync(nint window, Func<Task> waitForDeactivation)
    {
        if (Environment.GetCommandLineArgs() is not [_, ReturnFromGame, var id] ||
            !uint.TryParse(id, out var gamePid) || gamePid == 0 || BlackoutSurface.Topmost(window)) return;

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize |
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder;
        bool raised = false;
        try
        {
            foreach (int delay in new[] { 0, 80, 160, 320 })
            {
                if (delay != 0) await Task.Delay(delay);
                if (!NativeMethods.IsWindow(window) || NativeMethods.IsIconic(window)) return;
                if (!NativeMethods.IsWindowVisible(window)) continue;
                var current = OverlayNative.GetForegroundWindow();
                NativeMethods.GetWindowThreadProcessId(current, out var pid);
                if (current != 0 && pid != gamePid && pid != Environment.ProcessId) return;
                if (!raised || pid == gamePid)
                    raised |= NativeMethods.SetWindowPos(window, -1, 0, 0, 0, 0, flags);
                if (pid != Environment.ProcessId) NativeMethods.SetForegroundWindow(window);
            }
            // 部分无边框游戏失焦后仍为置顶窗口。此时只保留到设置页第一次失焦。
            if (raised && OverlayNative.GetForegroundWindow() == window && HasTopmostWindow(gamePid))
                await waitForDeactivation();
        }
        finally
        {
            if (raised && NativeMethods.IsWindow(window))
                NativeMethods.SetWindowPos(window, -2, 0, 0, 0, 0, flags);
        }
    }

    private static bool HasTopmostWindow(uint gamePid)
    {
        bool found = false;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            found = pid == gamePid && NativeMethods.IsWindowVisible(hwnd) &&
                !NativeMethods.IsIconic(hwnd) && BlackoutSurface.Topmost(hwnd);
            return !found;
        }, 0);
        return found;
    }
}
