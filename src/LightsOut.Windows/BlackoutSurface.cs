using LightsOut.Core;

namespace LightsOut.Windows;

internal interface IPeripheralSurface : IDisposable
{
    void Show(PixelRect monitor, PixelRect client);
    void Hide();
}

internal sealed class BlackoutSurface : IPeripheralSurface
{
    private readonly nint[] windows = new nint[4];
    private (PixelRect, PixelRect)? shown;
    private readonly OverlayNative.WindowProc paint = OverlayNative.DefWindowProc;
    private const string ClassName = "LightsOut.PureBlack";
    private bool registered, needsHide;

    public void Show(PixelRect monitor, PixelRect client)
    {
        if (shown == (monitor, client)) return;
        var instance = OverlayNative.GetModuleHandle(null);
        if (!registered)
        {
            var wc = new OverlayNative.WindowClass { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<OverlayNative.WindowClass>(),
                ClassName = ClassName, Procedure = paint, Instance = instance, Brush = OverlayNative.GetStockObject(4) };
            DesktopCatalog.Check(OverlayNative.RegisterClassEx(ref wc) != 0, "注册纯黑外围");
            registered = true;
        }
        PixelRect[] bands = [
            new(monitor.X, monitor.Y, monitor.Width, client.Y - monitor.Y),
            new(monitor.X, client.Bottom, monitor.Width, monitor.Bottom - client.Bottom),
            new(monitor.X, client.Y, client.X - monitor.X, client.Height),
            new(client.Right, client.Y, monitor.Right - client.Right, client.Height)
        ];
        needsHide = true; // Also hide windows if a later band fails to show.
        for (var i = 0; i < bands.Length; i++)
        {
            var band = bands[i];
            if (band.IsEmpty)
            {
                if (windows[i] != 0) OverlayNative.ShowWindow(windows[i], 0);
                continue;
            }
            // DefWindowProc fills the invalidated region with the stock BLACK_BRUSH.
            if (windows[i] == 0)
                windows[i] = OverlayNative.CreateWindowEx(0x08000080, ClassName, "", 0x80000000,
                    0, 0, 0, 0, 0, 0, instance, 0);
            DesktopCatalog.Check(windows[i] != 0, "创建关灯窗口");
            DesktopCatalog.Check(NativeMethods.SetWindowPos(windows[i], -1, band.X, band.Y, band.Width, band.Height,
                NativeMethods.SwpNoActivate | 0x40), "显示黑边");
        }
        shown = (monitor, client);
    }

    public void Hide()
    {
        if (!needsHide) return;
        needsHide = false;
        foreach (var w in windows)
            if (w != 0) OverlayNative.ShowWindow(w, 0);
        shown = null;
    }

    public void Dispose()
    {
        foreach (var w in windows)
            if (w != 0) OverlayNative.DestroyWindow(w);
        if (registered) OverlayNative.UnregisterClass(ClassName, OverlayNative.GetModuleHandle(null));
    }
}
