using System.Runtime.InteropServices;
using System.Text;
using LightsOut.Core;

namespace LightsOut.Windows;

public static class TaskbarVisibility
{
    private const int SwHide = 0, SwShowNA = 8;
    private const int HiddenBySession = 1, RestoreRequested = 2;
    private const uint MonitorDefaultToNearest = 2;
    private static readonly string[] Classes = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativeMethods.Point point, uint flags);

    internal static uint ShellProcessId()
    {
        var desktop = NativeMethods.GetShellWindow();
        if (desktop == 0) return 0;
        NativeMethods.GetWindowThreadProcessId(desktop, out var pid);
        return pid;
    }

    internal static bool IsTaskbar(nint window)
    {
        var name = new StringBuilder(64);
        return NativeMethods.GetClassName(window, name, name.Capacity) > 0 && Array.IndexOf(Classes, name.ToString()) >= 0;
    }

    private static IEnumerable<nint> Windows()
    {
        foreach (var name in Classes)
        {
            nint window = 0;
            while ((window = FindWindowExW(0, window, name, null)) != 0) yield return window;
        }
    }

    internal static void HideOnGameMonitor(SessionRecord record, uint shellPid)
    {
        if (shellPid == 0) return;
        var bounds = record.Display.Bounds;
        var center = new NativeMethods.Point { X = bounds.X + bounds.Width / 2, Y = bounds.Y + bounds.Height / 2 };
        var monitor = MonitorFromPoint(center, 0);
        if (monitor == 0) return;
        var tag = record.WindowTag + ".Taskbar";
        foreach (var window in Windows())
        {
            NativeMethods.GetWindowThreadProcessId(window, out var owner);
            if (owner != shellPid || MonitorFromWindow(window, MonitorDefaultToNearest) != monitor) continue;
            // Re-entering the game can race a SHOW already queued by Alt+Tab.
            if (!NativeMethods.IsWindowVisible(window) && NativeMethods.GetProp(window, tag) != RestoreRequested) continue;

            // The guardian can discover this exact Explorer window even if Host dies before the hide is processed.
            if (!NativeMethods.SetProp(window, tag, HiddenBySession) || !NativeMethods.ShowWindowAsync(window, SwHide))
            {
                if (NativeMethods.IsWindow(window)) throw new InvalidOperationException("无法临时隐藏目标屏幕的任务栏。");
            }
        }
    }

    internal static void RestoreOwned(SessionRecord record)
    {
        var tag = record.WindowTag + ".Taskbar";
        foreach (var window in Windows())
        {
            if (NativeMethods.GetProp(window, tag) == 0) continue;
            // Always enqueue SHOW after HIDE, even if a rapid Alt+Tab precedes the shell's first visibility change.
            if (!NativeMethods.SetProp(window, tag, RestoreRequested) || !NativeMethods.ShowWindowAsync(window, SwShowNA))
            {
                if (NativeMethods.GetProp(window, tag) != 0)
                    throw new InvalidOperationException("无法恢复关灯会话隐藏的任务栏。");
            }
        }
    }

    internal static void ConfirmShown(nint window, string tag)
    {
        if (NativeMethods.GetProp(window, tag) == RestoreRequested && NativeMethods.IsWindowVisible(window))
            NativeMethods.RemoveProp(window, tag);
    }

    public static async Task RecoverAsync(SessionRecord record)
    {
        RestoreOwned(record);
        var tag = record.WindowTag + ".Taskbar";
        // Only the recovery worker waits for confirmation. The foreground message loop never waits for Explorer.
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var pending = false;
            foreach (var window in Windows())
            {
                ConfirmShown(window, tag);
                if (NativeMethods.GetProp(window, tag) != 0) pending = true;
            }
            if (!pending) return;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("任务栏尚未恢复可见，已保留恢复记录。");
    }
}
