using System.Numerics;
using LightsOut.Core;

namespace LightsOut.Windows;

// The four windows share one cross-section of the light, sampled in physical
// pixels. Negative distances are in the matte, positive ones over the picture.
internal sealed class RibbonFrame
{
    internal const int EnterMs = 1080, ExitMs = 760;
    private const float Meet = .51f;
    internal readonly PixelRect Top, Bottom, Left, Right;
    private readonly PixelRect picture;
    private readonly int stripe, outside;
    private readonly int[] ink;
    private readonly int[] tips;
    private readonly int tipLength;
    private int head;
    private bool closed = true;
    private float glint, glintWidth;

    internal RibbonFrame(PixelRect area, PixelRect display)
    {
        picture = area;
        stripe = Math.Clamp((int)Math.Round(Math.Min(area.Width, area.Height) / 160d), 2, 16);
        outside = 14 * stripe;
        int inside = 5 * stripe;
        ink = new int[outside + inside];
        tipLength = 20 * stripe;
        tips = new int[ink.Length * tipLength];

        // Don't spill onto a neighbouring display. Top and bottom own the
        // corners, so even the translucent part is composited exactly once.
        int l = Math.Clamp(area.X - display.X, 0, outside);
        int r = Math.Clamp(display.Right - area.Right, 0, outside);
        int t = Math.Clamp(area.Y - display.Y, 0, outside);
        int b = Math.Clamp(display.Bottom - area.Bottom, 0, outside);
        Top = new(area.X - l, area.Y - t, area.Width + l + r, t + inside);
        Bottom = new(area.X - l, area.Bottom - inside, Top.Width, b + inside);
        Left = new(area.X - l, area.Y + inside, l + inside, area.Height - 2 * inside);
        Right = new(area.Right - inside, Left.Y, r + inside, Left.Height);
    }

    private static float Smooth(float a, float b, float x)
    {
        float p = Math.Clamp((x - a) / (b - a), 0, 1);
        return p * p * (3 - 2 * p);
    }

    private static float Glow(float x, float width) => MathF.Exp(-.5f * x * x / (width * width));

    // UpdateLayeredWindow expects premultiplied BGRA, including the soft halo.
    private static int Pack(Vector3 rgb, float opacity)
    {
        int a = (int)(Math.Clamp(opacity, 0, 1) * 255 + .5f);
        var c = Vector3.Clamp(rgb, Vector3.Zero, Vector3.One) * a + new Vector3(.5f);
        return (a << 24) | ((int)c.X << 16) | ((int)c.Y << 8) | (int)c.Z;
    }

    internal void SetPhase(double phase)
    {
        float t = (float)phase;
        float travel = .35f * (t / Meet) + .65f * Smooth(0, Meet, t);
        head = (int)((picture.Width + picture.Height + 6 * stripe) * travel) - 5 * stripe;
        if (t < Meet && !closed) return; // Only the tips move until the frame closes.
        closed = t >= Meet;
        glint = Smooth(Meet, .54f, t) * (1 - Smooth(.54f, .69f, t));
        glintWidth = 7 + 24 * Smooth(Meet, .67f, t);

        // A brief squeeze on contact, then let the red, amber and green
        // fronts coast apart. The last glint stays visible even at a flush edge.
        float pulse = Smooth(Meet, .57f, t) * (1 - Smooth(.57f, .665f, t));
        float remaining = 1 - Smooth(.57f, 1, t);
        float spread = 1 - remaining * remaining;
        float fade = 1 - Smooth(.68f, 1, t);
        float spacing = 1 - .42f * pulse;
        float blur = .1f + .15f * pulse + 3.1f * spread * spread;
        float half = .5f * spacing;
        float Band(float x) =>
            1 - Smooth(half - blur, half + blur, MathF.Abs(x)) +
            (.07f + .28f * pulse + .18f * spread) * Glow(x, .76f + 1.75f * spread);

        var red = new Vector3(.67f, .19f, .12f);
        var amber = new Vector3(.97f, .64f, .24f);
        var sage = new Vector3(.57f, .76f, .64f);
        var cream = new Vector3(1, .94f, .78f);
        for (int i = 0; i < ink.Length; i++)
        {
            float d = (i - outside + .5f) / stripe;
            float r = Band(d - 1.5f + spacing + 12 * spread);
            float a = Band(d - 1.5f + 7.4f * spread);
            float g = Band(d - 1.5f - spacing + 4 * spread);
            float echo = .79f * spread * Glow(d - 2.7f * (1 - spread), .14f + .72f * spread);
            float energy = r + a + g + echo;
            var color = (red * r + amber * a + sage * g + cream * echo) / Math.Max(.001f, energy);
            color = Vector3.Lerp(color, cream, .43f * pulse) * (1 + .36f * spread);
            float opacity = energy * fade * (1 - Smooth(11, 14, -d)) * (1 - Smooth(4, 5, d));
            ink[i] = Pack(color, opacity);
            if (closed || ink[i] == 0) continue;
            for (int j = 0; j < tipLength; j++)
            {
                float light = .62f * Glow(j, stripe * 2) + .38f * Glow(j, stripe * 8);
                tips[i * tipLength + j] = Pack(Vector3.Lerp(color, cream, light), opacity * (1 + 5 * light));
            }
        }
    }

    internal void Draw(PixelRect strip, int[] pixels)
    {
        if (!closed)
            DrawSweep(strip, pixels);
        else if (strip == Left || strip == Right)
        {
            // The sides have no corners. Repeat the same cross-section.
            var row = pixels.AsSpan(0, strip.Width);
            ink.AsSpan(ink.Length - strip.Width).CopyTo(row);
            if (strip == Right) row.Reverse();
            for (int offset = strip.Width; offset < pixels.Length; offset += strip.Width)
                row.CopyTo(pixels.AsSpan(offset));
        }
        else
        {
            DrawBloom(strip, pixels);
            if (glint > 0 && strip == Top) DrawGlint(pixels);
        }
    }

    private void DrawSweep(PixelRect strip, int[] pixels)
    {
        // Only the immediate lip of the picture is lit before the wave expands.
        int x0 = strip.X - picture.X, y0 = strip.Y - picture.Y;
        int start = Math.Max(x0, -2 * stripe);
        int end = Math.Min(x0 + strip.Width, picture.Width + 2 * stripe);
        Array.Clear(pixels);
        for (int y = y0; y < y0 + strip.Height; y++)
        {
            int index = (y - y0) * strip.Width;
            int dy = Math.Min(y, picture.Height - 1 - y);
            if (dy < -2 * stripe) continue;
            int side = picture.Width / 2 + picture.Height - 1 - y;
            for (int x = start; x < end; x++)
            {
                // Two mirrored paths from bottom centre, with slanted ends.
                int dx = Math.Min(x, picture.Width - 1 - x);
                int d = Math.Min(dx, dy);
                int turn = Math.Max(0, dx - dy);
                int distance = side + (y == dy ? turn : -turn) + d / 2;
                int behind = head - distance;
                if (behind < 0) continue;
                int sample = d + outside;
                pixels[index + x - x0] = behind < tipLength ? tips[sample * tipLength + behind] : ink[sample];
            }
        }
    }

    private void DrawBloom(PixelRect strip, int[] pixels)
    {
        int left = picture.X - strip.X, right = strip.Right - picture.Right;
        for (int y = 0; y < strip.Height; y++)
        {
            int dy = strip == Top ? strip.Y + y - picture.Y : picture.Bottom - 1 - strip.Y - y;
            int inset = Math.Max(0, dy);
            var row = pixels.AsSpan(y * strip.Width, strip.Width);
            row.Slice(left + inset, picture.Width - 2 * inset).Fill(ink[outside + dy]);
            // Outside the picture the light rounds each corner as it expands.
            for (int dx = -Math.Max(left, right); dx < inset; dx++)
            {
                int d = dy < 0 ? -(int)MathF.Sqrt(dx * dx + dy * dy) : dx;
                int pixel = d < -outside ? 0 : ink[outside + d];
                if (dx >= -left) row[left + dx] = pixel;
                if (dx >= -right) row[strip.Width - 1 - right - dx] = pixel;
            }
        }
    }

    // At contact the two cream tips stretch into one short lens streak.
    private void DrawGlint(int[] pixels)
    {
        int centre = picture.X - Top.X + picture.Width / 2;
        int radius = Math.Min(picture.Width / 2, 72 * stripe);
        // Separate the horizontal and vertical profiles to keep the exponential
        // evaluations out of the pixel loop.
        Span<Vector3> rows = stackalloc Vector3[Math.Min(Top.Height, 15 * stripe)];
        int first = Top.Height - rows.Length;
        for (int y = first; y < Top.Height; y++)
        {
            float d = (y + Top.Y - picture.Y + .5f) / stripe;
            float v = d - 1.5f;
            rows[y - first] = new Vector3(Glow(v, .32f), .75f * Glow(v, 2.2f), Glow(v, 3.4f))
                * (glint * (1 - Smooth(4, 5, d)));
        }
        for (int x = -radius; x < radius; x++)
        {
            float u = (x + .5f) / stripe;
            var column = new Vector3(Glow(u, glintWidth), Glow(u, 5), Glow(u, .36f));
            for (int y = first; y < Top.Height; y++)
            {
                float light = Vector3.Dot(column, rows[y - first]);
                if (light < .002f) continue;
                int index = y * Top.Width + centre + x;
                int pixel = pixels[index];
                float keep = 1 - Math.Min(1, light);
                var source = new Vector3((pixel >> 16) & 255, (pixel >> 8) & 255, pixel & 255);
                var result = source * keep + new Vector3(255, 238, 190) * (1 - keep);
                int alpha = (int)(255 - (255 - (pixel >>> 24)) * keep + .5f);
                pixels[index] = (alpha << 24) | ((int)result.X << 16) | ((int)result.Y << 8) | (int)result.Z;
            }
        }
    }
}
