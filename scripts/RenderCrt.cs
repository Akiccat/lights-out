// Offline artwork baker. Compile with Framework64 csc /r:System.Drawing.dll,
// then pass the assets directory as the only argument. It is not part of the app.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

static class RenderCrt
{
    struct Rgb
    {
        public double R, G, B;
        public Rgb(double r, double g, double b)
        {
            R = r;
            G = g;
            B = b;
        }

        public static Rgb operator *(Rgb c, double n)
        {
            return new Rgb(c.R * n, c.G * n, c.B * n);
        }

        public static Rgb operator +(Rgb a, Rgb b)
        {
            return new Rgb(a.R + b.R, a.G + b.G, a.B + b.B);
        }
    }

    struct Sample
    {
        public Rgb Color;
        public double Alpha;
        public Sample(Rgb color, double alpha)
        {
            Color = color;
            Alpha = alpha;
        }

        public void Over(Rgb color, double coverage)
        {
            if (coverage <= 0)
                return;
            double old = Alpha * (1 - coverage);
            Alpha = old + coverage;
            Color = Color * (old / Alpha) + color * (coverage / Alpha);
        }
    }

    static readonly Rgb Ivory = new Rgb(208, 201, 179);
    static readonly Rgb Dark = new Rgb(47, 45, 39);
    static readonly Rgb Light = new Rgb(255, 249, 232);
    static double Clamp(double v)
    {
        return Math.Max(0, Math.Min(1, v));
    }

    static double Mix(double a, double b, double t)
    {
        return a + (b - a) * t;
    }

    static Rgb Mix(Rgb a, Rgb b, double t)
    {
        return a * (1 - t) + b * t;
    }

    static double Ease(double a, double b, double x)
    {
        double t = Clamp((x - a) / (b - a));
        return t * t * (3 - 2 * t);
    }

    static double Gauss(double n)
    {
        return Math.Exp(-n * n);
    }

    static double Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            return (h ^ (h >> 16)) / 4294967295.0;
        }
    }

    static double Noise(double x, double y)
    {
        int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
        double u = x - i, v = y - j;
        u = u * u * (3 - 2 * u);
        v = v * v * (3 - 2 * v);
        return Mix(Mix(Hash(i, j), Hash(i + 1, j), u), Mix(Hash(i, j + 1), Hash(i + 1, j + 1), u), v);
    }

    // Signed distance in artwork units. Positive distances are outside.
    static double RoundBox(double x, double y, double cx, double cy, double hw, double hh, double radius)
    {
        double a = Math.Abs(x - cx) - hw + radius, b = Math.Abs(y - cy) - hh + radius;
        return Math.Min(Math.Max(a, b), 0) + Math.Sqrt(Math.Max(a, 0) * Math.Max(a, 0) + Math.Max(b, 0) * Math.Max(b, 0)) - radius;
    }

    static double CabinetEdge(double x, double y)
    {
        return RoundBox(x, y, 240, 145.5, 234, 141.5, 12);
    }

    static double TubeEdge(double x, double y)
    {
        double u = (x - 240) / 222, v = (y - 134) / 125;
        return RoundBox(x, y, 240, 134, 222 - 3.7 * v * v, 124 - 3 * u * u, 16);
    }

    static double Bevel(double inside, double radius)
    {
        double t = Clamp(inside / radius) - 1;
        return radius * Math.Sqrt(Math.Max(0, 1 - t * t));
    }

    static double Grain(double x, double y)
    {
        return .062 * Noise(2.7 * x, 2.7 * y) + .023 * Noise(8 * x + 16, 8 * y);
    }

    static double CabinetHeight(double x, double y)
    {
        double d = TubeEdge(x, y);
        double face = Bevel(-CabinetEdge(x, y), 5.3) - 6 * (1 - Ease(-2, 5.5, d));
        // A narrow mould parting line and the radius of its two lips.
        return face - .45 * Gauss((y - 262.9) / .46) + Grain(x, y);
    }

    static Rgb Plastic(double nx, double ny, Rgb pigment, double tooth, double occlusion)
    {
        double length = Math.Sqrt(1 + nx * nx + ny * ny);
        nx /= length;
        ny /= length;
        double nz = 1 / length;
        double key = Math.Max(0, -.54 * nx - .64 * ny + .55 * nz);
        double fill = Math.Max(0, .72 * nx - .16 * ny + .49 * nz);
        double spec = Math.Pow(Math.Max(0, -.31 * nx - .37 * ny + .875 * nz), 26);
        return (pigment * (.50 + .65 * key + .21 * fill + tooth) + Light * (.088 * spec)) * occlusion;
    }

    static Rgb Cabinet(double x, double y)
    {
        const double step = .13;
        double nx = (CabinetHeight(x - step, y) - CabinetHeight(x + step, y)) / (2 * step);
        double ny = (CabinetHeight(x, y - step) - CabinetHeight(x, y + step)) / (2 * step);
        double fleck = Hash((int)(x * 5), (int)(y * 5)) - .5;
        double age = Noise(x * .033, y * .033) - .5;
        double d = TubeEdge(x, y);
        double occlusion = .95 + .05 * Ease(0, 6, d);
        occlusion *= 1 - .07 * Gauss((y - 263) / .48);
        Rgb pigment = Ivory + new Rgb(5, 2, -7) * age;
        return Plastic(nx, ny, pigment, .027 * fleck + .023 * age, occlusion);
    }

    static Rgb Glass(double x, double y, double d)
    {
        double u = (x - 240) / 222, v = (y - 134) / 124;
        double radius = u * u * .63 + v * v * .37;
        // Reflection in a convex surface, with the long softbox just outside
        // the active raster. The dark lower reflection anchors the glass.
        double windowX = u + .64 + .09 * v;
        double windowY = v + .98 - .14 * (u + .1) * (u + .1);
        double softbox = Math.Exp(-Math.Pow(windowX / .69, 4) - Math.Pow(windowY / .13, 2));
        double rimLight = Gauss((windowY - .02) / .022) * Gauss((windowX + .08) / .49);
        double sideBox = Gauss((u + 1.005 - .035 * v * v) / .033) * Gauss((v + .35) / .52);
        double broad = Gauss((u + .88) / .56) * Gauss((v + .63) / .7);
        double edge = Ease(8, 0, -d);
        double cast = 1 - .44 * Math.Exp(Math.Min(0, d * .32)) * (.8 - .2 * v);
        double grain = Hash((int)(x * 5), (int)(y * 5)) - .5;
        Rgb body = Mix(new Rgb(27, 35, 33), new Rgb(13, 21, 21), Clamp(radius * .83 + .24 * v));
        return (body + new Rgb(55, 59, 57) * softbox + new Rgb(25, 27, 25) * rimLight + new Rgb(41, 44, 40) * sideBox + new Rgb(17, 19, 19) * broad + new Rgb(11, 12, 11) * (edge * (.55 + .35 * v)) + new Rgb(2, 2, 2) * grain) * cast;
    }

    static void Recess(ref Rgb surface, double d, double dy)
    {
        double edge = 1 - Ease(-.18, .22, d);
        surface = Mix(surface, new Rgb(41, 38, 32) * (.78 + .26 * Ease(-1, 1, dy)), edge);
        surface = Mix(surface, Light, .27 * Gauss((d - .36) / .27) * Ease(-.4, .7, dy));
    }

    static Rgb ConsoleControls(double x, double y, Rgb surface)
    {
        if (x > 23 && x < 120 && y > 266 && y < 280)
        {
            // Individual recessed louvres with an illuminated lower lip.
            double col = Math.Round((x - 30) / 5.9);
            if (col >= 0 && col < 15)
            {
                double d = RoundBox(x, y, 30 + col * 5.9, 273, 1.2, 4.7, .9);
                Recess(ref surface, d, y - 273 + .38 * (x - 30 - col * 5.9));
            }
        }

        if (x > 347 && x < 386 && y > 268 && y < 279)
        {
            double socket = RoundBox(x, y, 366.5, 273.5, 15.4, 3.55, 1.4);
            Recess(ref surface, socket, y - 273.5);
            double wheel = RoundBox(x, y, 366, 273.9, 12.8, 2.45, 1.1);
            double ribs = .5 + .5 * Math.Cos((x - 366) * 2.85);
            double crown = Gauss((y - 272.9) / 1.6);
            surface = Mix(surface, new Rgb(74, 72, 62) * (.57 + .36 * ribs + .42 * crown), 1 - Ease(-.18, .18, wheel));
        }

        double led = RoundBox(x, y, 403, 273.4, 3.2, 1.55, 1.45);
        if (led < 1.4)
        {
            Recess(ref surface, led - .55, y - 273.4);
            surface = Mix(surface, new Rgb(106, 141, 78) + new Rgb(68, 76, 68) * Gauss((y - 273) / .7), 1 - Ease(-.2, .25, led));
        }

        if (x > 418 && x < 450 && y > 265 && y < 283)
        {
            double socket = RoundBox(x, y, 434, 273.5, 13.2, 5.85, 2.6);
            Recess(ref surface, socket, y - 273.5);
            double button = RoundBox(x, y, 434, 273.1, 11.75, 4.6, 1.8);
            double light = .91 + .09 * Ease(2, -3, y - 273) + .15 * Gauss((button + .6) / .4) * Ease(1, -2, y - 273);
            surface = Mix(surface, Ivory * light, 1 - Ease(-.15, .2, button));
            // Silk-screened standby glyph on the rocker.
            double dx = x - 434, dy = y - 273.1;
            double ring = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - 2.25) - .28;
            if (dy < -.5 && Math.Abs(dx) < 1.1)
                ring = 10;
            double glyph = Math.Min(ring, RoundBox(x, y, 434, 271.75, .31, 1.37, .2));
            surface = Mix(surface, Dark, .7 * (1 - Ease(-.12, .18, glyph)));
        }

        return surface;
    }

    static Sample Chassis(double x, double y)
    {
        Sample sample = new Sample(new Rgb(54, 49, 40), .22 * Gauss((x - 240) / 115) * Gauss((y - 312.7) / 2.2));
        // Short tilt joint in the cabinet's shadow, and a cast ABS foot.
        double neck = RoundBox(x, y, 240, 288, 90, 14, 7);
        if (neck < .4)
        {
            double shade = .46 + .36 * Ease(284, 301, y) + .07 * Gauss((x - 178) / 31);
            shade -= .07 * Ease(55, 89, Math.Abs(x - 240));
            sample.Over(Ivory * shade, 1 - Ease(-.18, .18, neck));
        }

        double foot = RoundBox(x, y, 240, 306, 132 - 8 * (1 - Ease(299, 310, y)), 7.3, 5.6);
        if (foot < .4)
        {
            double shade = .85 + .21 * Gauss((y - 301) / 2.1) - .22 * Ease(306, 314, y);
            shade -= .06 * Ease(105, 132, Math.Abs(x - 240));
            shade -= .22 * Gauss((x - 240) / 85) * Gauss((y - 299) / 2);
            sample.Over(Ivory * (shade + .022 * (Noise(3 * x, 3 * y) - .5)), 1 - Ease(-.18, .18, foot));
        }

        double edge = CabinetEdge(x, y);
        if (edge < .4)
        {
            double d = TubeEdge(x, y);
            Rgb color;
            if (d < -.5)
                color = Glass(x, y, d);
            else
            {
                color = Cabinet(x, y);
                double gasket = 1 - Ease(.6, 2.05, d);
                color = Mix(color, new Rgb(49, 48, 40) * (.81 + .23 * Ease(10, 250, y)), gasket);
                if (d < .5)
                    color = Mix(Glass(x, y, d), color, Ease(-.5, .5, d));
                if (y > 264)
                    color = ConsoleControls(x, y, color);
            }

            sample.Over(color, 1 - Ease(-.18, .18, edge));
        }

        return sample;
    }

    // The tube's projected pattern is a separate transparent texture so the
    // client area can move across the glass and keep its physical aspect ratio.
    static double Line(double distance)
    {
        return 1 - Ease(-.12, .12, distance);
    }

    static double Box(double x, double y, double cx, double cy, double hw, double hh)
    {
        return Line(Math.Max(Math.Abs(x - cx) - hw, Math.Abs(y - cy) - hh));
    }

    static readonly double[] BarEdges =
    {
        68,
        78,
        82,
        89,
        93,
        98,
        101,
        105,
        108,
        111,
        114,
        116,
        119,
        121,
        124,
        125.5,
        128,
        129.5,
        132,
        133,
        135,
        136
    };
    static double Pattern(double x, double y)
    {
        double dx = Math.Abs(x - 102), dy = Math.Abs(y - 56);
        double gx = Math.Abs(dx - 15 * Math.Round(dx / 15)), gy = Math.Abs(dy - 15 * Math.Round(dy / 15));
        double grid = .21 * Line(Math.Min(gx, gy) - .34) * Box(x, y, 102, 56, 90, 45);
        double circle = .91 * Line(Math.Abs(Math.Sqrt(dx * dx + dy * dy) - 39.5) - .73);
        double marks = Math.Max(Box(dx, dy, 87, 48, 6, .58), Box(dx, dy, 93, 42, .58, 6));
        marks = Math.Max(marks, Math.Max(Box(dx, dy, 51.5, 0, 10.5, .55), Box(dx, dy, 0, 37.5, .55, 11.5)));
        marks = Math.Max(marks, Box(dx, dy, 0, 30, 7.5, .5));
        double value = Math.Max(grid, Math.Max(circle, .77 * marks));
        if (y > 47.8 && y < 62.2)
        {
            for (int i = 0; i < BarEdges.Length; i += 2)
            {
                double a = BarEdges[i], b = BarEdges[i + 1];
                value = Math.Max(value, Box(x, y, (a + b) * .5, 55, (b - a) * .5, 7));
            }
        }

        if (Math.Abs(x - 103) < 28.1)
        {
            int cell = Math.Max(0, Math.Min(3, (int)((x - 75) / 14)));
            value = Math.Max(value, (.85 - .18 * cell) * Box(x, y, 103, 67.5, 28, 2.5));
        }

        for (int i = 0; i < 3; i++)
            value = Math.Max(value, .72 * Box(x, y, 102, 36 + 3 * i, 23 + 3 * i, .55));
        return Math.Max(value, .7 * Box(x, y, 102, 76, 23, .65));
    }

    static double[] Blur(double[] signal, int w, int h, int radius, double sigma)
    {
        var weights = new double[radius * 2 + 1];
        double sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            weights[i + radius] = Math.Exp(-i * i / (2 * sigma * sigma));
            sum += weights[i + radius];
        }

        for (int i = 0; i < weights.Length; i++)
            weights[i] /= sum;
        var rows = new double[w * h];
        var result = new double[w * h];
        Parallel.For(0, h, y =>
        {
            for (int x = radius; x < w - radius; x++)
                for (int k = -radius; k <= radius; k++)
                    rows[y * w + x] += signal[y * w + x + k] * weights[k + radius];
        });
        Parallel.For(radius, h - radius, y =>
        {
            for (int x = 0; x < w; x++)
                for (int k = -radius; k <= radius; k++)
                    result[y * w + x] += rows[(y + k) * w + x] * weights[k + radius];
        });
        return result;
    }

    static void SavePhosphor(string path)
    {
        const int w = 816, h = 448;
        var signal = new double[w * h];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
                signal[y * w + x] = Pattern((x + .5) / 4, (y + .5) / 4);
        });
        var focus = Blur(signal, w, h, 4, 1.1);
        var halo = Blur(signal, w, h, 14, 4.6);
        Save(path, w, h, (x, y) =>
        {
            int i = y * w + x;
            double scan = .87 + .13 * Math.Cos(Math.PI * y * .5);
            double emission = Clamp((.48 * signal[i] + .49 * focus[i] + .40 * halo[i]) * scan);
            Rgb tint = Mix(new Rgb(102, 177, 138), new Rgb(201, 235, 187), Math.Sqrt(emission));
            return new Sample(tint, emission * (.97 + .03 * Hash(x, y)));
        });
    }

    static byte Byte(double n)
    {
        return (byte)Math.Max(0, Math.Min(255, Math.Round(n)));
    }

    static void Save(string path, int width, int height, Func<int, int, Sample> paint)
    {
        byte[] pixels = new byte[width * height * 4];
        Parallel.For(0, height, delegate (int y)
        {
            for (int x = 0; x < width; x++)
            {
                Sample s = paint(x, y);
                int i = (y * width + x) * 4;
                pixels[i] = Byte(s.Color.B);
                pixels[i + 1] = Byte(s.Color.G);
                pixels[i + 2] = Byte(s.Color.R);
                pixels[i + 3] = Byte(255 * s.Alpha);
            }
        });
        using (var image = new Bitmap(width, height, PixelFormat.Format32bppArgb))
        {
            var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            image.UnlockBits(data);
            image.Save(path, ImageFormat.Png);
        }
    }

    static void Main(string[] args)
    {
        Save(Path.Combine(args[0], "CrtChassis.png"), 1440, 948, (x, y) => Chassis((x + .5) / 3, (y + .5) / 3));
        SavePhosphor(Path.Combine(args[0], "CrtPhosphor.png"));
    }
}
