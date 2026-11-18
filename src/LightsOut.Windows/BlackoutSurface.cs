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

    public void Show(PixelRect monitor, PixelRect client)
    {
        if (shown == (monitor, client)) return;
        PixelRect[] bands = [
            new(monitor.X, monitor.Y, monitor.Width, client.Y - monitor.Y),
            new(monitor.X, client.Bottom, monitor.Width, monitor.Bottom - client.Bottom),
            new(monitor.X, client.Y, client.X - monitor.X, client.Height),
            new(client.Right, client.Y, monitor.Right - client.Right, client.Height)
        ];
        for (var i = 0; i < bands.Length; i++)
        {
            var band = bands[i];
            if (band.IsEmpty)
            {
                if (windows[i] != 0) OverlayNative.ShowWindow(windows[i], 0);
                continue;
            }
            // STATIC / SS_BLACKRECT paints on demand. No transparent or layered window.
            if (windows[i] == 0)
                windows[i] = OverlayNative.CreateWindowEx(0x08000080, "STATIC", "", 0x80000004,
                    0, 0, 0, 0, 0, 0, OverlayNative.GetModuleHandle(null), 0);
            DesktopCatalog.Check(windows[i] != 0, "创建关灯窗口");
            DesktopCatalog.Check(NativeMethods.SetWindowPos(windows[i], -1, band.X, band.Y, band.Width, band.Height,
                NativeMethods.SwpNoActivate | 0x40), "显示黑边");
        }
        shown = (monitor, client);
    }

    public void Hide()
    {
        foreach (var w in windows)
            if (w != 0) OverlayNative.ShowWindow(w, 0);
        shown = null;
    }

    public void Dispose()
    {
        foreach (var w in windows)
            if (w != 0) OverlayNative.DestroyWindow(w);
    }
}
