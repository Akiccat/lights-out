using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public sealed record MonitorRange(uint Min, uint Current, uint Max);
public sealed record MonitorPictureValues(MonitorRange? Brightness, MonitorRange? Contrast);

public static class MonitorPicture
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativeMethods.Point point, uint flags);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] handles);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitor(nint physical);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(nint physical, out uint min, out uint value, out uint max);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorContrast(nint physical, out uint min, out uint value, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(nint physical, uint value);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorContrast(nint physical, uint value);

    private static T WithMonitor<T>(DisplayInfo selection, Func<nint, T> operation)
    {
        var display = DesktopCatalog.Displays().SingleOrDefault(d => d.DeviceId == selection.DeviceId)
            ?? throw new IOException("目标显示器已断开，请重新选择。");
        var logical = MonitorFromPoint(new NativeMethods.Point { X = display.Bounds.X, Y = display.Bounds.Y }, 0);
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(), DeviceName = "" };
        var device = new NativeMethods.DisplayDevice { Size = (uint)Marshal.SizeOf<NativeMethods.DisplayDevice>() };
        if (logical == 0 || !NativeMethods.GetMonitorInfo(logical, ref info) ||
            !NativeMethods.EnumDisplayDevices(info.DeviceName, 0, ref device, 1) || device.DeviceId != display.DeviceId ||
            !GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out var count) || count != 1)
            throw new IOException("无法为目标屏确定唯一的 DDC/CI 设备。");
        var handles = new PhysicalMonitor[1];
        if (!GetPhysicalMonitorsFromHMONITOR(logical, 1, handles)) throw new IOException("显示器没有响应 DDC/CI。");
        try { return operation(handles[0].Handle); }
        finally { DestroyPhysicalMonitor(handles[0].Handle); }
    }

    private static MonitorRange? ReadRange(nint handle, bool brightness)
    {
        uint min, value, max;
        var ok = brightness ? GetMonitorBrightness(handle, out min, out value, out max) :
            GetMonitorContrast(handle, out min, out value, out max);
        return ok && max > min && value >= min && value <= max ? new(min, value, max) : null;
    }

    public static MonitorPictureValues Read(DisplayInfo display) => WithMonitor(display, h =>
        new MonitorPictureValues(ReadRange(h, true), ReadRange(h, false)));

    public static MonitorRange Set(DisplayInfo display, bool brightness, uint value) => WithMonitor(display, h =>
    {
        var range = ReadRange(h, brightness) ?? throw new IOException("显示器未返回可调范围。");
        if (value < range.Min || value > range.Max) throw new ArgumentOutOfRangeException(nameof(value));
        if (!(brightness ? SetMonitorBrightness(h, value) : SetMonitorContrast(h, value)))
            throw new IOException("显示器拒绝修改，请检查 DDC/CI 开关和当前画面模式。");
        return ReadRange(h, brightness) ?? throw new IOException("已发送，无法回读显示器的实际值。");
    });
}
