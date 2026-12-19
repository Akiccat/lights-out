using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

/// <summary>
/// 游戏仍在原客户区收取输入。自绘光标随游戏画面一起缩放，Windows 系统指针不会被 DWM 缩放。
/// </summary>
internal sealed class ThumbnailSurface : IPeripheralSurface
{
    private readonly nint source;
    private readonly OverlayNative.WindowProc paint = OverlayNative.DefWindowProc;
    private nint hwnd, thumb;
    private bool registered, shown, backgroundOnly;

    private const string ClassName = "LightsOut.ThumbnailOverlay";
    private const uint ThumbnailDestination = 0x1, ThumbnailOpacity = 0x4, ThumbnailVisible = 0x8,
        ThumbnailSourceClientOnly = 0x10;

    // dwmapi.h 使用 1 字节对齐，BYTE 后面紧接着两个 32 位 BOOL。
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeMethods.Rect Destination, Source;
        public byte Opacity;
        public int Visible, SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);

    public ThumbnailSurface(nint source)
    {
        this.source = source;
    }

    // 每个会话只有一个固定布局。先在消息线程创建隐藏的目标窗口，游戏回到前台时才显示。
    internal void Prepare(PixelRect monitor, PixelRect client)
    {
        var instance = OverlayNative.GetModuleHandle(null);
        var wc = new OverlayNative.WindowClass
        {
            Size = (uint)Marshal.SizeOf<OverlayNative.WindowClass>(),
            Procedure = paint,
            Instance = instance,
            Brush = OverlayNative.GetStockObject(4), // BLACK_BRUSH
            ClassName = ClassName
        };
        DesktopCatalog.Check(OverlayNative.RegisterClassEx(ref wc) != 0, "注册缩略图关灯窗口");
        registered = true;
        const uint exStyle = 0x80000u | 0x20u | 0x08000000u | 0x80u; // LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW
        hwnd = OverlayNative.CreateWindowEx(exStyle, ClassName, "", NativeMethods.WsPopup,
            monitor.X, monitor.Y, monitor.Width, monitor.Height, 0, 0, instance, 0);
        DesktopCatalog.Check(hwnd != 0, "创建缩略图关灯窗口");
        BlackoutSurface.SquareCorners(hwnd);
        DesktopCatalog.Check(SetLayeredWindowAttributes(hwnd, 0, 255, 0x2), "设置缩略图关灯窗口");

        var hr = DwmRegisterThumbnail(hwnd, source, out var handle);
        if (hr < 0 || handle == 0)
            throw new InvalidOperationException($"无法注册游戏缩略图（DWM 0x{hr:X8}）。");
        thumb = handle;
        var destination = new NativeMethods.Rect
        {
            Left = client.X - monitor.X, Top = client.Y - monitor.Y,
            Right = client.Right - monitor.X, Bottom = client.Bottom - monitor.Y
        };
        var props = new ThumbnailProperties
        {
            Flags = ThumbnailDestination | ThumbnailOpacity | ThumbnailVisible | ThumbnailSourceClientOnly,
            Destination = destination, Opacity = 255, Visible = 1, SourceClientAreaOnly = 1
        };
        hr = DwmUpdateThumbnailProperties(thumb, ref props);
        if (hr < 0) throw new InvalidOperationException($"无法设置游戏缩略图（DWM 0x{hr:X8}）。");
    }

    public void Show(PixelRect monitor, PixelRect client, bool foreground)
    {
        if (backgroundOnly) SetBackgroundOnly(false);
        BlackoutSurface.PlaceCover(hwnd, source, monitor, foreground);
        shown = true;
    }

    public void ShowBackground(PixelRect monitor)
    {
        if (!backgroundOnly) SetBackgroundOnly(true);
        BlackoutSurface.SendToBack(hwnd, monitor);
        shown = true;
    }

    private void SetBackgroundOnly(bool value)
    {
        var props = new ThumbnailProperties { Flags = ThumbnailVisible, Visible = value ? 0 : 1 };
        Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumb, ref props));
        backgroundOnly = value;
    }

    public void Hide()
    {
        if (!shown) return;
        OverlayNative.ShowWindow(hwnd, 0);
        shown = false;
    }

    public void Dispose()
    {
        if (thumb != 0)
        {
            DwmUnregisterThumbnail(thumb);
            thumb = 0;
        }
        if (registered)
        {
            if (hwnd != 0) OverlayNative.DestroyWindow(hwnd);
            hwnd = 0;
            OverlayNative.UnregisterClass(ClassName, OverlayNative.GetModuleHandle(null));
            registered = false;
        }
    }
}
