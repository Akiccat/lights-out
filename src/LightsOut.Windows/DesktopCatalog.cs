using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LightsOut.Core;

namespace LightsOut.Windows;

public static class DesktopCatalog
{
    public static uint WindowDpi(nint hwnd)
    {
        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        return dpi == 0 ? 96u : dpi;
    }

    public static void EnsurePhysicalCoordinates()
    {
        NativeMethods.SetProcessDpiAwarenessContext(-4); // Per Monitor V2; manifest may already set it.
        if (!NativeMethods.AreDpiAwarenessContextsEqual(NativeMethods.GetThreadDpiAwarenessContext(), -4))
            throw new InvalidOperationException("无法进入 Per-Monitor V2 DPI 模式，已停止窗口操作。");
    }

    public static IReadOnlyList<DisplayInfo> Displays()
    {
        var result = new List<DisplayInfo>();
        Exception? error = null;
        NativeMethods.EnumMonitorCallback callback = (nint monitor, nint _, ref NativeMethods.Rect rectangle, nint parameter) =>
        {
            try
            {
                var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), DeviceName = "" };
                Check(NativeMethods.GetMonitorInfo(monitor, ref info), "读取显示器");
                var device = new NativeMethods.DisplayDevice { Size = (uint)Marshal.SizeOf<NativeMethods.DisplayDevice>() };
                var found = NativeMethods.EnumDisplayDevices(info.DeviceName, 0, ref device, 1);
                result.Add(new DisplayInfo(info.DeviceName, found && !string.IsNullOrWhiteSpace(device.DeviceId) ? device.DeviceId : info.DeviceName,
                    found && !string.IsNullOrWhiteSpace(device.DeviceString) ? device.DeviceString : info.DeviceName,
                    ToRect(info.Monitor), ToRect(info.Work), (info.Flags & 1) != 0));
                return true;
            }
            catch (Exception ex) { error = ex; return false; }
        };
        var success = NativeMethods.EnumDisplayMonitors(0, 0, callback, 0);
        if (error is not null) throw error;
        Check(success, "枚举显示器");
        return result.OrderByDescending(d => d.IsPrimary).ThenBy(d => d.DeviceName).ToArray();
    }

    public static IReadOnlyList<WindowInfo> Windows(int? processId = null)
    {
        var result = new List<WindowInfo>();
        NativeMethods.EnumWindowCallback callback = (hwnd, _) =>
        {
            try
            {
                if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindow(hwnd, 4) != 0) return true;
                if (processId is int pid && (NativeMethods.GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != pid))
                    return true;
                var title = new StringBuilder(1024);
                NativeMethods.GetWindowText(hwnd, title, title.Capacity);
                if (title.Length == 0) return true;
                var identity = Identify(hwnd);
                if (identity.ProcessId == Environment.ProcessId || IsShell(identity)) return true;
                var style = ReadStyle(hwnd, NativeMethods.GwlStyle);
                if ((style & NativeMethods.WsChild) != 0) return true;
                if (NativeMethods.DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                var extended = ReadStyle(hwnd, NativeMethods.GwlExStyle);
                var clientArea = ClientArea(hwnd);
                result.Add(new WindowInfo(identity, title.ToString(), clientArea, NativeMethods.GetDpiForWindow(hwnd),
                    NativeMethods.IsIconic(hwnd), NativeMethods.IsZoomed(hwnd),
                    (extended & NativeMethods.ExTopmost) != 0,
                    IsFullscreen(style, extended, clientArea)));
            }
            catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException or OverflowException)
            {
                // Windows can close during EnumWindows; inaccessible processes are not selectable.
            }
            return true;
        };
        Check(NativeMethods.EnumWindows(callback, 0), "枚举窗口");
        return result.OrderBy(w => w.Identity.ProcessName).ToArray();
    }

    public static WindowIdentity Identify(nint hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) throw new InvalidOperationException("目标窗口已不存在。");
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (thread == 0 || pid == 0) throw new InvalidOperationException("无法识别窗口所属进程。");
        using var process = Process.GetProcessById(checked((int)pid));
        var name = new StringBuilder(256);
        if (NativeMethods.GetClassName(hwnd, name, name.Capacity) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new WindowIdentity(hwnd.ToInt64(), process.Id, process.StartTime.ToUniversalTime().Ticks,
            thread, name.ToString(), process.ProcessName);
    }

    public static bool Matches(WindowIdentity expected)
    {
        var hwnd = (nint)expected.Handle;
        if (!NativeMethods.IsWindow(hwnd)) return false;
        try { return Identify(hwnd) == expected; }
        catch (Exception ex) when ((ex is Win32Exception or ArgumentException or InvalidOperationException)
                                   && !NativeMethods.IsWindow(hwnd)) { return false; }
    }

    public static PixelRect ClientArea(nint hwnd)
    {
        Check(NativeMethods.GetClientRect(hwnd, out var client), "读取客户区");
        var origin = new NativeMethods.Point { X = client.Left, Y = client.Top };
        Check(NativeMethods.ClientToScreen(hwnd, ref origin), "转换客户区物理坐标");
        return new PixelRect(origin.X, origin.Y, checked(client.Right - client.Left), checked(client.Bottom - client.Top));
    }

    /// <summary>
    /// 保守拦截置顶、无标题栏且铺满屏幕的窗口。仅凭窗口样式无法确认是否独占全屏。
    /// 其余铺满屏幕的窗口由 WindowController 根据实际客户区选择缩放方式。
    /// </summary>
    public static bool IsFullscreen(uint style, uint extendedStyle, PixelRect clientArea)
    {
        if ((style & NativeMethods.WsCaption) != 0) return false;
        if ((extendedStyle & NativeMethods.ExTopmost) == 0) return false;
        if (clientArea.IsEmpty) return false;
        return Displays().Any(d => d.Bounds == clientArea);
    }

    internal static uint ReadStyle(nint hwnd, int index)
    {
        NativeMethods.SetLastError(0);
        var value = NativeMethods.GetWindowLongPtr(hwnd, index);
        var error = Marshal.GetLastWin32Error();
        if (value == 0 && error != 0) throw new Win32Exception(error, "读取窗口样式失败。");
        return unchecked((uint)value.ToInt64());
    }

    internal static void Check(bool success, string operation)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error(), operation + "失败；若游戏以管理员权限运行，请使用相同权限或将游戏改为普通权限。");
    }

    internal static bool IsShell(WindowIdentity identity) => identity.ClassName is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
        || (nint)identity.Handle == NativeMethods.GetShellWindow() || (nint)identity.Handle == NativeMethods.GetDesktopWindow();
    internal static PixelRect ToRect(NativeMethods.Rect rect) => new(rect.Left, rect.Top, checked(rect.Right - rect.Left), checked(rect.Bottom - rect.Top));
    internal static NativeMethods.Rect FromRect(PixelRect rect) => new() { Left = rect.X, Top = rect.Y, Right = rect.Right, Bottom = rect.Bottom };
}
