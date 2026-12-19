using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using global::Windows.Foundation;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private const int TrailSegments = 12;
    private const float TrailLength = 240;
    private const double FlightPeriod = 6.8;
    private const double InitialPhase = .75;

    // A point shed by the star is carried down the chart. The older the point,
    // the more the flight path opens out and drifts towards the left edge.
    private readonly record struct Wake(Vector2 Center, Vector2 Radius)
    {
        public Vector2 At(float side) => Center + side * Radius;

        public static Wake Sample(double phase, float distance)
        {
            // The ribbon keeps the depth the star had when it passed this point.
            // Dampen the vertical motion towards the foreground to avoid folds.
            const float initialLag = .021f, stretch = .000011f;
            float lag = initialLag - 2 * stretch * distance;
            float angle = (float)phase - distance * (initialLag - stretch * distance);
            var (sin, cos) = MathF.SinCos(angle);
            var (rise, dip) = MathF.SinCos(2 * angle - .45f);
            float amplitude = 51 - .108f * distance;
            float damping = MathF.Exp(-distance / 74);
            float lift = damping * (7 * dip - 7 * sin + 16 * cos);
            var center = new Vector2(88 - .19f * distance + amplitude * sin, 63 + lift + distance);

            // The local normal keeps the bands wide through a turn.
            float dx = -.19f - .108f * sin - lag * amplitude * cos;
            float dy = 1 - lift / 74 + damping * lag * (14 * rise + 7 * cos + 16 * sin);
            var normal = Vector2.Normalize(new Vector2(dy, -dx));
            float spread = (1.35f + .174f * distance) * (1 + .34f * cos * damping);
            return new Wake(center, normal * spread);
        }
    }

    private sealed class TrailBand
    {
        private readonly float left, right;
        private readonly PathFigure shape = new() { IsClosed = true, IsFilled = true };
        private readonly BezierSegment[] down = new BezierSegment[TrailSegments];
        private readonly BezierSegment[] up = new BezierSegment[TrailSegments];
        private readonly LineSegment end = new();

        internal TrailBand(XamlPath path, float from, float to)
        {
            left = from;
            right = to;
            for (int i = 0; i < TrailSegments; i++)
                shape.Segments.Add(down[i] = new BezierSegment());
            shape.Segments.Add(end);
            for (int i = TrailSegments - 1; i >= 0; i--)
                shape.Segments.Add(up[i] = new BezierSegment());
            var geometry = new PathGeometry();
            geometry.Figures.Add(shape);
            path.Data = geometry;
        }

        private static Point ToPoint(Vector2 p) => new(p.X, p.Y);

        internal void Move(ReadOnlySpan<Wake> wake)
        {
            shape.StartPoint = ToPoint(wake[1].At(left));
            end.Point = ToPoint(wake[^2].At(right));
            // Catmull-Rom tangents, with an extra sample beyond each end.
            for (int i = 0; i < TrailSegments; i++)
            {
                Vector2 a = wake[i + 1].At(left), b = wake[i + 2].At(left);
                down[i].Point1 = ToPoint(a + (b - wake[i].At(left)) / 6);
                down[i].Point2 = ToPoint(b - (wake[i + 3].At(left) - a) / 6);
                down[i].Point3 = ToPoint(b);
                a = wake[i + 1].At(right);
                b = wake[i + 2].At(right);
                up[i].Point1 = ToPoint(b - (wake[i + 3].At(right) - a) / 6);
                up[i].Point2 = ToPoint(a + (b - wake[i].At(right)) / 6);
                up[i].Point3 = ToPoint(a);
            }
        }
    }

    private void ConfigureTrail()
    {
        // The paper between the strokes masks the moving globe below.
        TrailBand[] bands = [
            new(RibbonPaper, -.93f, .93f), new(RedTrail, -.86f, -.46f),
            new(GoldTrail, -.20f, .20f), new(GreenTrail, .46f, .86f)
        ];
        var meridians = Meridians.Children.Cast<XamlPath>().Select(line =>
        {
            var scale = new ScaleTransform();
            line.RenderTransform = scale;
            return (line, scale);
        }).ToArray();
        var clock = new Stopwatch();
        bool active = true;
        double lastFrame = -1;

        static Point Orbit(double t) => new(-8 + 192 * t + 4 * t * t, 210 + 2 * t - 69 * t * t);

        void DrawChart(double phase)
        {
            // The distant satellite track barely shifts. The nearer globe
            // crosses it a little faster as the camera follows the star.
            var (swing, depth) = Math.SinCos(phase);
            SkyPose.X = -2 * swing;
            SkyPose.Y = -2 * depth;
            GlobePose.TranslateX = -8 * swing;
            GlobePose.TranslateY = -5 * depth;

            // A projected meridian is a semicircle compressed by its longitude.
            // Let each line emerge beyond the right margin and fade at the limb.
            double spin = phase / Math.Tau;
            spin -= Math.Floor(spin);
            for (int i = 0; i < meridians.Length; i++)
            {
                var (line, scale) = meridians[i];
                double angle = (i + spin) * Math.PI / (2 * meridians.Length);
                scale.ScaleX = Math.Sin(angle);
                line.Opacity = Math.Min(1, 4 * Math.Cos(angle));
            }

            double t = .5 + .41 * Math.Sin(phase - 1.2);
            Satellite.X = -6 + 136 * t + 55 * t * t;
            Satellite.Y = 167 - 186 * t + 83 * t * t;
            WestSpark.ScaleX = WestSpark.ScaleY = .75 + .28 * Math.Sin(phase * 2);
            EastSpark.ScaleX = EastSpark.ScaleY = .75 + .28 * Math.Cos(phase * 2);

            // Trim a short stretch of the printed quadratic behind the beacon.
            // Using its tangent at the tip keeps both curves exactly coincident.
            t = .795 - .084 * Math.Cos(phase - .55);
            double span = .155 * Math.Sin(phase - .55);
            var point = Orbit(t);
            Beacon.X = point.X;
            Beacon.Y = point.Y;
            ArcStart.StartPoint = Orbit(t - span);
            ArcTip.Point1 = new Point(point.X - span * (96 + 4 * t), point.Y - span * (1 - 69 * t));
            ArcTip.Point2 = point;
        }

        void Pose(double phase)
        {
            Span<Wake> samples = stackalloc Wake[TrailSegments + 3];
            for (int i = 0; i < samples.Length; i++) samples[i] = Wake.Sample(phase, (TrailLength / TrailSegments) * (i - 1));
            foreach (var band in bands) band.Move(samples);

            StarPose.TranslateX = samples[1].Center.X;
            StarPose.TranslateY = samples[1].Center.Y;
            double depth = Math.Cos(phase);
            StarPose.ScaleX = StarPose.ScaleY = .84 + .24 * depth;
            StarPose.Rotation = 9 * depth;
            TrailStar.Opacity = .92 + .08 * depth;

            double age = phase * 2 / Math.Tau;
            age -= Math.Floor(age);
            var sparkle = Wake.Sample(phase, (float)(18 + 180 * age)).At(-.66f);
            Glint.TranslateX = sparkle.X;
            Glint.TranslateY = sparkle.Y;
            Glint.ScaleX = Glint.ScaleY = Math.Pow(Math.Sin(age * Math.PI), 2);
            DrawChart(phase);
        }

        void Render(object? sender, object args)
        {
            double now = clock.Elapsed.TotalSeconds;
            if (now - lastFrame < 1d / 64) return;
            lastFrame = now;
            Pose(InitialPhase + now % FlightPeriod * Math.Tau / FlightPeriod);
        }

        void Pause()
        {
            if (!clock.IsRunning) return;
            CompositionTarget.Rendering -= Render;
            clock.Stop();
        }

        void Resume()
        {
            if (!active || !FlightMark.IsLoaded || FlightMark.Visibility != Visibility.Visible || !systemUi.AnimationsEnabled)
            {
                Pause();
                return;
            }
            if (clock.IsRunning) return;
            clock.Start();
            CompositionTarget.Rendering += Render;
        }

        Pose(InitialPhase);
        FlightMark.Loaded += (_, _) => Resume();
        FlightMark.Unloaded += (_, _) => Pause();
        FlightMark.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Resume());
        Activated += (_, e) =>
        {
            active = e.WindowActivationState != WindowActivationState.Deactivated;
            Resume();
        };
        var queue = DispatcherQueue;
        void MotionChanged(global::Windows.UI.ViewManagement.UISettings sender, object args) => queue.TryEnqueue(Resume);
        systemUi.AnimationsEnabledChanged += MotionChanged;
        Closed += (_, _) =>
        {
            active = false;
            systemUi.AnimationsEnabledChanged -= MotionChanged;
            Pause();
        };
    }
}
