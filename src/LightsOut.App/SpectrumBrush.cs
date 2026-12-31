using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using global::Windows.UI;

namespace LightsOut.App;

internal sealed partial class SpectrumBrush : XamlCompositionBrushBase
{
    private readonly CompositionLinearGradientBrush brush;
    private readonly bool repeat;

    internal SpectrumBrush(Compositor compositor, Color background, bool repeat = false)
    {
        this.repeat = repeat;
        FallbackColor = background;
        brush = compositor.CreateLinearGradientBrush();
        brush.StartPoint = new Vector2(1.1f, .5f);
        brush.EndPoint = new Vector2(2.1f, .5f);
        void Stop(float at, Color color) => brush.ColorStops.Add(compositor.CreateColorGradientStop(at, color));
        Stop(0, background);
        Stop(.27f, Color.FromArgb(255, 217, 228, 216));
        Stop(.5f, Color.FromArgb(255, 255, 249, 231));
        Stop(.72f, Color.FromArgb(255, 243, 218, 184));
        Stop(1, background);
    }

    internal void Play()
    {
        var compositor = brush.Compositor;
        var linear = compositor.CreateLinearEasingFunction();
        void Sweep(string property, float offset)
        {
            var motion = compositor.CreateVector2KeyFrameAnimation();
            motion.Duration = TimeSpan.FromMilliseconds(repeat ? 1650 : 560);
            if (repeat) motion.IterationBehavior = AnimationIterationBehavior.Forever;
            motion.InsertKeyFrame(0, new Vector2(offset - 1.1f, .5f), linear);
            motion.InsertKeyFrame(1, new Vector2(offset + 1.1f, .5f), linear);
            brush.StartAnimation(property, motion);
        }
        Sweep(nameof(brush.StartPoint), 0);
        Sweep(nameof(brush.EndPoint), 1);
    }

    protected override void OnConnected()
    {
        CompositionBrush = brush;
        if (repeat) Play();
    }

    protected override void OnDisconnected()
    {
        if (repeat)
        {
            brush.StopAnimation(nameof(brush.StartPoint));
            brush.StopAnimation(nameof(brush.EndPoint));
        }
        CompositionBrush = null;
    }
}
