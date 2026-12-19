using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace LightsOut.App;

internal static class NumberMotion
{
    // The slider owns the accessible value. The display only follows it, including
    // changes from keyboard input and a rollback after an unsuccessful write.
    internal static FrameworkElement Readout(Slider slider, UISettings settings)
    {
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(strip, AccessibilityView.Raw);
        int places = Math.Max($"{slider.Minimum:0}".Length, $"{slider.Maximum:0}".Length);
        var digits = new Digit[places];
        string shown = $"{slider.Value:0}".PadLeft(places);
        for (int i = 0; i < places; i++)
        {
            digits[i] = new Digit(shown[i]);
            strip.Children.Add(digits[i].Slot);
        }
        long lastChange = 0, lastGlide = 0;
        slider.ValueChanged += (_, e) =>
        {
            string next = $"{e.NewValue:0}".PadLeft(places);
            if (next == shown) return;
            shown = next;
            // Share one cadence across all places. Fast drags keep the new
            // number legible and retarget the current glide without queuing.
            long now = Environment.TickCount64;
            bool fast = now - lastChange < 115;
            lastChange = now;
            bool animate = strip.IsLoaded && settings.AnimationsEnabled && (!fast || now - lastGlide >= 65);
            if (fast && animate) lastGlide = now;
            float travel = (e.NewValue > e.OldValue ? 1 : -1) * (fast ? 2 : 9);
            for (int i = 0; i < places; i++)
                digits[i].Show(next[i], travel, fast, animate);
        };
        return strip;
    }

    private sealed class Digit
    {
        internal Grid Slot { get; } = new() { Width = 10, Height = 26 };
        private readonly Glyph current, previous;

        internal Digit(char initial)
        {
            previous = new Glyph(Slot, ' ');
            current = new Glyph(Slot, initial);
        }

        internal void Show(char next, float travel, bool fast, bool animate)
        {
            if ((fast || !animate) && previous.Text != " ") previous.Text = " ";
            string old = current.Text;
            if (old[0] == next) return;
            current.Text = next.ToString();
            if (!animate) return;
            if (!fast)
            {
                previous.Text = old;
                previous.Roll(false, -travel);
            }
            current.Roll(true, travel, fast);
        }
    }

    private sealed class Glyph
    {
        private readonly Grid layer = new();
        private readonly TextBlock ink;
        private DropShadow? blur;
        internal string Text { get => ink.Text; set => ink.Text = value; }

        internal Glyph(Grid slot, char initial)
        {
            ink = new TextBlock
            {
                FontFamily = (FontFamily)Application.Current.Resources["InstrumentFont"],
                Foreground = (Brush)Application.Current.Resources["BrickBrush"],
                FontSize = 15, Text = initial.ToString(), TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAccessibilityView(ink, AccessibilityView.Raw);
            layer.VerticalAlignment = VerticalAlignment.Center;
            layer.Children.Add(ink);
            slot.Children.Add(layer);
        }

        internal void Roll(bool entering, float travel, bool fast = false)
        {
            var visual = ElementCompositionPreview.GetElementVisual(layer);
            var compositor = visual.Compositor;
            if (blur == null)
            {
                // A zero-offset shadow is a blurred copy of this glyph's alpha
                // mask. Only the changing digit needs a surface, never the row.
                ElementCompositionPreview.SetIsTranslationEnabled(layer, true);
                blur = compositor.CreateDropShadow();
                blur.Color = ((SolidColorBrush)ink.Foreground).Color;
                blur.Mask = ink.GetAlphaMask();
                var sprite = compositor.CreateSpriteVisual();
                sprite.RelativeSizeAdjustment = System.Numerics.Vector2.One;
                sprite.Shadow = blur;
                ElementCompositionPreview.SetElementChildVisual(layer, sprite);
            }
            int duration = fast ? 100 : entering ? 225 : 145;
            void Tween(CompositionObject target, string property, float from, float to)
            {
                var animation = compositor.CreateScalarKeyFrameAnimation();
                animation.Duration = TimeSpan.FromMilliseconds(duration);
                animation.InsertKeyFrame(0, from);
                animation.InsertKeyFrame(1, to);
                target.StartAnimation(property, animation);
            }
            Tween(visual, "Translation.Y", entering ? travel : 0, entering ? 0 : travel);
            Tween(ElementCompositionPreview.GetElementVisual(ink), "Opacity", fast ? .65f : entering ? 0 : 1, entering ? 1 : 0);
            Tween(blur, "BlurRadius", fast ? 3 : entering ? 6 : 0, entering ? 0 : 6);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(duration);
            fade.InsertKeyFrame(0, fast ? .6f : 0);
            if (!fast) fade.InsertKeyFrame(entering ? .27f : .55f, .92f);
            fade.InsertKeyFrame(1, 0);
            blur.StartAnimation("Opacity", fade);
        }
    }
}
