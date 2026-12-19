using System.Diagnostics;
using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

// A short perimeter sweep, composited over the live picture. Only the four
// narrow strips belong to this animation. There is no copy of the game frame.
internal sealed class SurfaceMotion(SessionRecord session)
{
    private readonly nint game = (nint)session.Original.Identity.Handle;
    private volatile bool entranceCancelled;
    private int restack;

    internal void Restack() => Interlocked.Exchange(ref restack, 1);
    internal void CancelEntrance() => entranceCancelled = true;

    internal void Play(bool reverse)
    {
        entranceCancelled = reverse;
        try
        {
            const uint getClientAreaAnimation = 0x1042;
            if (!IsForeground() || !SystemParametersInfoW(getClientAreaAnimation, 0, out int enabled, 0) || enabled == 0)
                return;
            var clock = Stopwatch.StartNew();
            var worker = new Thread(() =>
            {
                try { Sweep(clock, reverse); }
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

    private void Sweep(Stopwatch clock, bool reverse)
    {
        var tag = session.WindowTag;
        // The normal restore path removes the tag after reading back the window.
        // Don't paint over the previous layout or hold up input release while waiting.
        if (reverse)
        {
            while (NativeMethods.GetProp(game, tag) != 0)
            {
                if (!IsForeground() || clock.ElapsedMilliseconds > 750) return;
                Thread.Sleep(12);
            }
        }
        if (!IsForeground() || (!reverse && entranceCancelled)) return;
        if (DwmFlush() < 0) return;
        var client = DesktopCatalog.ClientArea(game);
        // A DWM thumbnail and its input window have different bounds.
        var area = reverse ? client : session.Layout.ClientArea;
        if (!reverse && (clock.ElapsedMilliseconds > 140 || client != WindowController.ExpectedClientArea(session)))
            return;
        if (area.Width < 100 || area.Height < 100 || area.Width > 16384 || area.Height > 16384) return;

        var bands = new RibbonFrame(area.Width, area.Height);
        int depth = bands.Depth;
        using var top = new Edge(area.X, area.Y, area.Width, depth);
        using var bottom = new Edge(area.X, area.Bottom - depth, area.Width, depth);
        using var left = new Edge(area.X, area.Y + depth, depth, area.Height - 2 * depth);
        using var right = new Edge(area.Right - depth, area.Y + depth, depth, area.Height - 2 * depth);
        var edges = new[] { top, bottom, left, right };
        if (edges.Any(edge => !edge.Ready)) return;

        Restack();
        clock.Restart();
        double duration = reverse ? 440 : 600;
        while (IsForeground() && (reverse || !entranceCancelled))
        {
            double t = clock.Elapsed.TotalMilliseconds / duration;
            if (t >= 1 || (NativeMethods.GetProp(game, tag) != 0) == reverse ||
                DesktopCatalog.ClientArea(game) != client) break;
            bands.SetPhase(reverse ? 1 - t : t);
            bool raise = Interlocked.Exchange(ref restack, 0) != 0;
            foreach (var edge in edges)
            {
                bands.Draw(edge.Pixels, edge.X - area.X, edge.Y - area.Y, edge.Width, edge.Height);
                if (!edge.Present(raise)) return;
            }
            if (DwmFlush() < 0) break;
        }
    }

    // One distance coordinate shared by both halves of the perimeter.
    // Angled tips travel up from the lower centre and meet above the picture.
    private sealed class RibbonFrame(int width, int height)
    {
        private static readonly int[] Colors = [0x932E22, 0xE49D41, 0x93B29A];
        private readonly int stripe = Math.Clamp(Math.Min(width, height) / 148, 3, 16);
        internal int Depth => stripe * Colors.Length;
        private int head, tail;

        internal void SetPhase(double t)
        {
            double travel = width * .5 + height;
            double p = .32 * t + .68 * t * t * (3 - 2 * t);
            head = (int)((travel * 1.39 + 2 * Depth) * p + .024 * travel);
            tail = head - (int)(.39 * travel);
        }

        internal void Draw(int[] pixels, int x0, int y0, int w, int h)
        {
            int index = 0;
            for (int y = y0; y < y0 + h; y++)
            {
                int vertical = Math.Min(y, height - 1 - y);
                for (int x = x0; x < x0 + w; x++)
                {
                    int inset = Math.Min(vertical, Math.Min(x, width - 1 - x));
                    int s = Math.Abs(x - width / 2) + height - 1 - y + inset * 2;
                    pixels[index++] = s >= tail && s <= head
                        ? unchecked((int)0xFF000000) | Colors[inset / stripe] : 0;
                }
            }
        }
    }

    private sealed class Edge : IDisposable
    {
        internal readonly int X, Y, Width, Height;
        internal readonly int[] Pixels;
        private readonly nint window, dc, bitmap, previous, buffer;
        internal bool Ready => window != 0 && dc != 0 && bitmap != 0 && previous != 0 && buffer != 0;

        internal Edge(int x, int y, int width, int height)
        {
            X = x; Y = y; Width = width; Height = height;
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
            var position = new NativeMethods.Point { X = X, Y = Y };
            var size = new NativeMethods.Point { X = Width, Y = Height };
            uint blend = 0x01FF0000; // AC_SRC_OVER, 255, AC_SRC_ALPHA
            if (!UpdateLayeredWindow(window, 0, ref position, ref size, dc, ref origin, 0, ref blend, 2)) return false;
            if (!raise) return true;
            return NativeMethods.SetWindowPos(window, -1, X, Y, Width, Height,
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
