using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, SpectrumBrush> sectionColors = [];
    private Storyboard? sectionMotion;

    private void AttachSectionColors(NavigationViewItem item)
    {
        // All eight destinations share the sweep. Moving the pointer while a
        // row is lighting up should only change its resting colour.
        if (sectionColors.Count == 0)
        {
            var compositor = ElementCompositionPreview.GetElementVisual(WorkspaceNav).Compositor;
            foreach (var state in new[] { "Selected", "SelectedPointerOver", "SelectedPressed" })
            {
                var key = "NavigationViewItemBackground" + state;
                var background = (SolidColorBrush)WorkspaceNav.Resources[key];
                sectionColors.Add(key, new SpectrumBrush(compositor, background.Color));
            }
        }
        foreach (var (key, brush) in sectionColors) item.Resources[key] = brush;
    }

    private void MoveSectionMarker(Border? previous, Border? next)
    {
        double? inFlight = MarkerFlight.Opacity > 0 ? MarkerPose.TranslateY : null;
        sectionMotion?.Stop();
        sectionMotion = null;
        if (previous is not { IsLoaded: true, Tag: string } || next is not { IsLoaded: true, Tag: string } ||
            monitorPage == null || !MonitorNav.IsExpanded || !systemUi.AnimationsEnabled) return;

        Point Position(Border slot) => slot.TransformToVisual(WorkspaceNav)
            .TransformPoint(new Point(0, (slot.ActualHeight - MarkerFlight.Height) / 2));
        var from = Position(previous);
        var to = Position(next);
        double start = inFlight ?? from.Y;
        double distance = to.Y - start;
        if (Math.Abs(distance) < 1 || start < 0 || to.Y < 0 ||
            Math.Max(start, to.Y) + MarkerFlight.Height > WorkspaceNav.ActualHeight) return;

        foreach (var brush in sectionColors.Values) brush.Play();
        sectionMotion = new Storyboard();
        int duration = (int)Math.Clamp(190 + Math.Abs(distance) * .4, 210, 300);
        MarkerPose.TranslateX = to.X;
        MarkerPose.TranslateY = to.Y;
        MarkerPose.ScaleY = Math.Sign(distance);
        AddTween(sectionMotion, MarkerPose, "TranslateY", start, to.Y, duration);
        AddTween(sectionMotion, sidebarMarker, "Opacity", 0, 1, 105, duration - 95);
        AddTween(sectionMotion, MarkerFlight, "Opacity", 1, 0, 120, duration - 95);
        var stretch = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        void Scale(double time, double amount) => stretch.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(time * duration),
            Value = Math.Sign(distance) * amount,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        Scale(0, 1);
        Scale(.28, Math.Min(3.5, 1 + Math.Abs(distance) / 54));
        Scale(1, 1);
        Storyboard.SetTarget(stretch, MarkerPose);
        Storyboard.SetTargetProperty(stretch, "ScaleY");
        sectionMotion.Children.Add(stretch);
        monitorPage.AddSectionEntrance(sectionMotion, Math.Sign(distance));
        sectionMotion.Begin();
    }
}

public sealed partial class MonitorPanel
{
    internal void AddSectionEntrance(Storyboard motion, int direction)
    {
        // Only the destination changes. Keep navigation, actions and scroll
        // input live, and never restart the entrance as device values arrive.
        void Enter(FrameworkElement element, int shift, int duration)
        {
            var offset = new TranslateTransform();
            element.RenderTransform = offset;
            MainWindow.AddTween(motion, offset, "Y", direction * shift, 0, duration);
            MainWindow.AddTween(motion, element, "Opacity", .32, 1, duration - 45);
        }
        Enter(PageTitle, 8, 230);
        Enter(Notice, 10, 250);
        Enter(PageInputs, 17, 310);
    }
}
