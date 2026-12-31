using System.Diagnostics;
using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

// A short perimeter sweep, composited over the live picture. Only the four
// narrow strips belong to this animation. There is no copy of the game frame.
internal sealed class SurfaceMotion(SessionRecord session)
{
    private readonly nint game = (nint)session.Original.Identity.Handle;
    private readonly string tag = session.WindowTag;
    private bool entranceRequested;
    private volatile bool foregroundReady;
    private int restack;

    // Called on the session's message thread after the cover has been positioned.
    // Repeated foreground notifications can resume a pending entrance, never start a second one.
    internal void ShowForeground()
    {
        Interlocked.Exchange(ref restack, 1);
        foregroundReady = true;
        if (entranceRequested) return;
        entranceRequested = true;
        Play(reverse: false);
    }

    internal void LeaveForeground() => foregroundReady = false;

    internal void PlayRestore()
    {
        LeaveForeground();
        Play(reverse: true);
    }

    private void Play(bool reverse)
    {
        try
        {
            const uint getClientAreaAnimation = 0x1042;
            if (!SystemParametersInfoW(getClientAreaAnimation, 0, out int enabled, 0) || enabled == 0)
                return;
            var clock = Stopwatch.StartNew();
            var worker = new Thread(() =>
            {
                try
                {
                    if (reverse) Restore(clock);
                    else Enter(clock);
                }
                catch (Exception) { /* The visual can disappear without interrupting the session. */ }
            }) { Name = "LightsOut ribbons", IsBackground = !reverse };
            worker.Start();
        }
        catch (Exception) { /* The effect is optional, including on emergency restore. */ }
    }

    private bool IsForeground() =>
        OverlayNative.GetForegroundWindow() == game &&
        NativeMethods.GetWindowThreadProcessId(game, out var pid) == session.Original.Identity.ThreadId &&
        pid == session.Original.Identity.ProcessId &&
        NativeMethods.IsWindowVisible(game) && !NativeMethods.IsIconic(game);

    private bool ReadyForEntrance(PixelRect expected)
    {
        const int cloakedAttribute = 14;
        if (!foregroundReady || !IsForeground() || NativeMethods.GetProp(game, tag) != 1) return false;
        if (NativeMethods.DwmGetWindowAttribute(game, cloakedAttribute, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        // ClientToScreen can fail while the engine is switching display modes.
        try { return DesktopCatalog.ClientArea(game) == expected; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private void Enter(Stopwatch startup)
    {
        // A freshly launched game can take focus before DWM has finished its first
        // composition, then briefly lose it again. Only the visual worker waits.
        var expected = WindowController.ExpectedClientArea(session);
        const int windowMs = 3000;
        int attempts = 0;
        while (attempts < 3 && startup.ElapsedMilliseconds < windowMs && NativeMethods.GetProp(game, tag) == 1)
        {
            if (ReadyForEntrance(expected) && DwmFlush() >= 0 && ReadyForEntrance(expected))
            {
                attempts++;
                if (startup.ElapsedMilliseconds >= windowMs || Sweep(expected, reverse: false)) return;
            }
            Thread.Sleep(50);
        }
    }

    private void Restore(Stopwatch clock)
    {
        // The normal restore path removes the tag after reading back the window.
        // Don't paint over the previous layout or hold up input release while waiting.
        while (NativeMethods.GetProp(game, tag) != 0)
        {
            if (!IsForeground() || clock.ElapsedMilliseconds > 750) return;
            Thread.Sleep(12);
        }
        if (IsForeground() && DwmFlush() >= 0 && IsForeground())
            Sweep(DesktopCatalog.ClientArea(game), reverse: true);
    }

    // False means the handoff was interrupted before a visible sweep could start.
    private bool Sweep(PixelRect client, bool reverse)
    {
        // A DWM thumbnail and its input window have different bounds.
        var area = reverse ? client : session.Layout.ClientArea;
        if (area.Width < 100 || area.Height < 100 || area.Width > 16384 || area.Height > 16384) return true;

        var bands = new RibbonFrame(area, session.Display.Bounds);
        using var top = new Edge(bands.Top);
        using var bottom = new Edge(bands.Bottom);
        using var left = new Edge(bands.Left);
        using var right = new Edge(bands.Right);
        var edges = new[] { top, bottom, left, right };
        if (edges.Any(edge => !edge.Ready)) return false;

        Interlocked.Exchange(ref restack, 1);
        var clock = Stopwatch.StartNew();
        double duration = reverse ? RibbonFrame.ExitMs : RibbonFrame.EnterMs;
        double elapsed = 0, previous = 0;
        bool presented = false;
        while (elapsed < duration && clock.ElapsedMilliseconds < duration + 900)
        {
            if (reverse)
            {
                if (!IsForeground() || NativeMethods.GetProp(game, tag) != 0 || DesktopCatalog.ClientArea(game) != client) break;
            }
            else if (!ReadyForEntrance(client)) break;
            double t = elapsed / duration;
            bands.SetPhase(reverse ? 1 - t : t);
            bool raise = Interlocked.Exchange(ref restack, 0) != 0;
            foreach (var edge in edges)
            {
                bands.Draw(edge.Bounds, edge.Pixels);
                if (!edge.Present(raise)) return presented;
            }
            if (DwmFlush() < 0) break;
            // Don't let a single slow startup frame consume the whole animation.
            if (elapsed >= 100 && foregroundReady) presented = true;
            double now = clock.Elapsed.TotalMilliseconds;
            elapsed = reverse ? now : elapsed + Math.Min(now - previous, 75);
            previous = now;
        }
        return presented;
    }

    private sealed class Edge : IDisposable
    {
        internal readonly PixelRect Bounds;
        internal readonly int[] Pixels;
        private readonly nint window, dc, bitmap, previous, buffer;
        internal bool Ready => window != 0 && dc != 0 && bitmap != 0 && previous != 0 && buffer != 0;

        internal Edge(PixelRect bounds)
        {
            Bounds = bounds;
            var (x, y, width, height) = bounds;
            Pixels = new int[width * height];
            // LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW
            window = OverlayNative.CreateWindowEx(0x080800A0, "Static", "", NativeMethods.WsPopup,
                x, y, width, height, 0, 0, OverlayNative.GetModuleHandle(null), 0);
            if (window == 0) return;
            BlackoutSurface.SquareCorners(window);
            dc = CreateCompatibleDC(0);
            if (dc == 0) return;
            var info = new BitmapHeader(width, height);
            bitmap = CreateDIBSection(dc, ref info, 0, out buffer, 0, 0);
            if (bitmap != 0) previous = SelectObject(dc, bitmap);
        }

        internal bool Present(bool raise)
        {
            Marshal.Copy(Pixels, 0, buffer, Pixels.Length);
            var origin = new NativeMethods.Point();
            var position = new NativeMethods.Point { X = Bounds.X, Y = Bounds.Y };
            var size = new NativeMethods.Point { X = Bounds.Width, Y = Bounds.Height };
            uint blend = 0x01FF0000; // AC_SRC_OVER, 255, AC_SRC_ALPHA
            if (!UpdateLayeredWindow(window, 0, ref position, ref size, dc, ref origin, 0, ref blend, 2)) return false;
            if (!raise) return true;
            return NativeMethods.SetWindowPos(window, -1, Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height,
                NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder | 0x40);
        }

        public void Dispose()
        {
            if (window != 0) OverlayNative.DestroyWindow(window);
            if (previous != 0) SelectObject(dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader(int width, int height)
    {
        public uint Size = 40;
        public int Width = width, Height = -height;
        public ushort Planes = 1, Bits = 32;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Used, Important;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint hwnd, nint screen,
        ref NativeMethods.Point destination, ref NativeMethods.Point size, nint dc, ref NativeMethods.Point origin,
        uint key, ref uint blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
