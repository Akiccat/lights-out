using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

internal interface IPeripheralSurface : IDisposable
{
    void Show(PixelRect monitor, PixelRect client, bool foreground);
    void ShowBackground(PixelRect monitor);
    void Hide();
}

internal sealed class BlackoutSurface(nint game) : IPeripheralSurface
{
    private const string ClassName = "LightsOut.PureBlack";
    private const uint NoActivate = NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder;
    private const uint ShowWindow = NoActivate | 0x40;
    private readonly OverlayNative.WindowProc paint = OverlayNative.DefWindowProc;
    private nint mask, backdrop;
    private bool registered;

    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint dest, nint first, nint second, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    private static nint Create(nint instance, PixelRect area)
    {
        var hwnd = OverlayNative.CreateWindowEx(0x08000080, ClassName, "", NativeMethods.WsPopup,
            area.X, area.Y, area.Width, area.Height, 0, 0, instance, 0); // NOACTIVATE | TOOLWINDOW
        DesktopCatalog.Check(hwnd != 0, "创建关灯窗口");
        SquareCorners(hwnd);
        return hwnd;
    }

    internal static void SquareCorners(nint hwnd)
    {
        int square = 1; // DWMWCP_DONOTROUND，只设置我们自己的窗口。
        DwmSetWindowAttribute(hwnd, 33, ref square, sizeof(int));
    }

    private void Prepare(PixelRect monitor, PixelRect client)
    {
        var instance = OverlayNative.GetModuleHandle(null);
        var wc = new OverlayNative.WindowClass { Size = (uint)Marshal.SizeOf<OverlayNative.WindowClass>(),
            ClassName = ClassName, Procedure = paint, Instance = instance, Brush = OverlayNative.GetStockObject(4) };
        DesktopCatalog.Check(OverlayNative.RegisterClassEx(ref wc) != 0, "注册纯黑外围");
        registered = true;
        // 游戏后面铺一整块不透明黑底。即使系统给游戏加圆角，露出的也只有黑色。
        backdrop = Create(instance, monitor);
        if (client == monitor) return;
        mask = Create(instance, monitor);
        var frame = CreateRectRgn(0, 0, monitor.Width, monitor.Height);
        var opening = CreateRectRgn(client.X - monitor.X, client.Y - monitor.Y,
            client.Right - monitor.X, client.Bottom - monitor.Y);
        try
        {
            if (frame == 0 || opening == 0 || CombineRgn(frame, frame, opening, 4) == 0 ||
                SetWindowRgn(mask, frame, false) == 0)
                throw new InvalidOperationException("无法为游戏客户区创建黑边。");
            frame = 0; // SetWindowRgn 成功后由系统管理区域。
        }
        finally
        {
            if (opening != 0) DeleteObject(opening);
            if (frame != 0) DeleteObject(frame);
        }
    }

    public void Show(PixelRect monitor, PixelRect client, bool foreground)
    {
        if (!registered) Prepare(monitor, client);
        DesktopCatalog.Check(NativeMethods.SetWindowPos(backdrop, game, monitor.X, monitor.Y,
            monitor.Width, monitor.Height, ShowWindow), "放置游戏背后的黑色底板");
        if (mask != 0) PlaceCover(mask, game, monitor, foreground);
    }

    public void ShowBackground(PixelRect monitor)
    {
        if (mask != 0) OverlayNative.ShowWindow(mask, 0);
        if (backdrop != 0) SendToBack(backdrop, monitor);
    }

    internal static void SendToBack(nint window, PixelRect monitor) =>
        DesktopCatalog.Check(NativeMethods.SetWindowPos(window, 1, monitor.X, monitor.Y,
            monitor.Width, monitor.Height, ShowWindow), "放置桌面黑底"); // HWND_BOTTOM

    // 同一尺寸也必须重排。切出时罩层紧贴游戏上方，让开始菜单和其他应用照常显示。
    internal static void PlaceCover(nint cover, nint game, PixelRect monitor, bool foreground)
    {
        nint after = -1; // HWND_TOPMOST
        if (!foreground)
        {
            if (Topmost(cover))
                DesktopCatalog.Check(NativeMethods.SetWindowPos(cover, -2, 0, 0, 0, 0,
                    NoActivate | NativeMethods.SwpNoMove | NativeMethods.SwpNoSize), "取消黑边置顶");
            after = NativeMethods.GetWindow(game, 3); // GW_HWNDPREV
            if (after == cover) after = NativeMethods.GetWindow(cover, 3);
            if (after != 0 && Topmost(after)) after = 0; // HWND_TOP，留在非置顶组。
        }
        if (NativeMethods.SetWindowPos(cover, after, monitor.X, monitor.Y, monitor.Width, monitor.Height, ShowWindow))
            return;
        // 开始菜单可能在找前驱和实际重排之间关闭。等待下一次前台事件或层级复查。
        if (!foreground && after != 0 && !NativeMethods.IsWindow(after)) { OverlayNative.ShowWindow(cover, 0); return; }
        DesktopCatalog.Check(false, "显示关灯覆盖层");
    }

    internal static bool Topmost(nint window) =>
        (NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle).ToInt64() & NativeMethods.ExTopmost) != 0;

    public void Hide()
    {
        if (mask != 0) OverlayNative.ShowWindow(mask, 0);
        if (backdrop != 0) OverlayNative.ShowWindow(backdrop, 0);
    }

    public void Dispose()
    {
        if (mask != 0) OverlayNative.DestroyWindow(mask);
        if (backdrop != 0) OverlayNative.DestroyWindow(backdrop);
        if (registered) OverlayNative.UnregisterClass(ClassName, OverlayNative.GetModuleHandle(null));
    }
}
