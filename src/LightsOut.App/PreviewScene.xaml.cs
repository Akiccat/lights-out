using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace LightsOut.App;

public sealed partial class PreviewScene : UserControl
{
    private readonly UISettings settings = new();
    private readonly Storyboard settle = new();
    private readonly Storyboard pulse = new();
    private readonly Storyboard travel = new();
    private bool active, dragging;
    private double targetAngle, targetElevation;

    internal ImageSource MarkerSource { set => Marker.Source = VerticalMarker.Source = value; }

    public PreviewScene()
    {
        InitializeComponent();
        // The parent canvas switches off hit testing when the picture cannot move.
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            MainWindow.AddTween(settle, Corners.RenderTransform, axis, .91, 1, 310);
            MainWindow.AddTween(settle, Inches.RenderTransform, axis, .94, 1, 235);
            MainWindow.AddTween(pulse, Marker.RenderTransform, axis, .88, 1.08, 1650);
            MainWindow.AddTween(pulse, VerticalMarker.RenderTransform, axis, .88, 1.08, 1650);
        }
        pulse.AutoReverse = true;
        pulse.RepeatBehavior = RepeatBehavior.Forever;
        MainWindow.AddTween(settle, Inches, "Opacity", .45, 1, 210);
        MainWindow.AddTween(settle, PositionScale.RenderTransform, "Y", 6, 0, 365);
        MainWindow.AddTween(settle, VerticalScale.RenderTransform, "X", 4, 0, 365);
        Loaded += (_, _) => Calibrate();
        Unloaded += (_, _) => SetActive(false);
    }

    internal void SetActive(bool visible)
    {
        active = visible;
        if (!visible)
        {
            settle.Stop();
            travel.Stop();
        }
        UpdatePulse();
    }

    private void UpdatePulse()
    {
        pulse.Stop();
        if (active && !dragging && PositionScale.Visibility == Visibility.Visible && settings.AnimationsEnabled)
            pulse.Begin();
    }

    internal void SetReadout(double diagonal) => Inches.Text = $"{diagonal:0.#}″";

    internal void SetPosition(double x, double y)
    {
        // Follow the pointer directly while dragging. Ease between discrete alignments.
        var angle = (x - .5) * 36;
        var elevation = (.5 - y) * 36;
        if (targetAngle == angle && targetElevation == elevation) return;
        var (start, startElevation) = (Bearing.Angle, Elevation.Angle);
        travel.Stop();
        Bearing.Angle = targetAngle = angle;
        Elevation.Angle = targetElevation = elevation;
        if (!active || dragging || !settings.AnimationsEnabled) return;
        travel.Children.Clear();
        MainWindow.AddTween(travel, Bearing, "Angle", start, angle, 300);
        MainWindow.AddTween(travel, Elevation, "Angle", startElevation, elevation, 300);
        travel.Begin();
    }

    internal void SetDragging(bool value)
    {
        if (dragging == value) return;
        dragging = value;
        travel.Stop();
        settle.Stop();
        Corners.Opacity = dragging ? 1 : .82;
        UpdatePulse();
        if (!dragging) Calibrate();
    }

    private void ArrangeChart(object sender, SizeChangedEventArgs e)
    {
        var (width, height) = (e.NewSize.Width, e.NewSize.Height);
        bool showScale = width >= 126 && height >= 76;
        PositionScale.Visibility = VerticalScale.Visibility = showScale ? Visibility.Visible : Visibility.Collapsed;
        PositionScale.Height = Math.Max(0, Math.Min(height * .31, (width - 46) * 40 / 208));
        Corners.Visibility = width >= 60 && height >= 55 ? Visibility.Visible : Visibility.Collapsed;
        Readout.Visibility = width >= 46 && height >= 24 ? Visibility.Visible : Visibility.Collapsed;
        var offset = showScale ? PositionScale.Height * .58 : 0;
        // Center the vertical dial on the number when there is room. Keep the
        // endpoints clear of the corner marks on shallower, ultrawide pictures.
        var rise = Math.Clamp(height - 110, 0, offset);
        VerticalScale.Margin = new Thickness(0, 26, 4, 26 + rise);
        VerticalScale.Height = Math.Clamp(height - 52 - rise, 0, 112);
        var inset = showScale ? 12 + VerticalScale.Height * 26 / 104 : 12;
        Readout.Margin = new Thickness(inset, 0, inset, offset);
        var ruleHeight = height + offset - 2 * (PositionScale.Height + 10);
        VerticalRules.Visibility = showScale && ruleHeight >= 56 ? Visibility.Visible : Visibility.Collapsed;
        VerticalRules.Height = Math.Max(0, ruleHeight);
        bool compact = width < 126;
        LeftRule.Visibility = RightRule.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(ValueBox, compact ? 0 : 1);
        Grid.SetColumnSpan(ValueBox, compact ? 3 : 1);
        Inches.FontSize = compact ? 22 : 34;
        UpdatePulse();
        Calibrate();
    }

    internal void Calibrate()
    {
        settle.Stop();
        if (!dragging && IsLoaded && settings.AnimationsEnabled) settle.Begin();
    }
}
