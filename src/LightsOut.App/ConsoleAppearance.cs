using LightsOut.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using global::Windows.UI;
using global::Windows.UI.ViewManagement;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private readonly UISettings systemUi = new();
    private PixelRect? lastScanArea;
    private Storyboard? scan;
    private Storyboard? arrival;

    private void ConfigureConsole()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        AppWindow.SetIcon(Path.Combine(assets, "LightsOut.ico"));
        TitleMark.Source = ReadBitmap(Path.Combine(assets, "Eclipse.png"));
        ChassisImage.Source = ReadBitmap(Path.Combine(assets, "CrtChassis.png"));
        PhosphorImage.Source = ReadBitmap(Path.Combine(assets, "CrtPhosphor.png"));

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBand);
            var bar = AppWindow.TitleBar;
            bar.PreferredHeightOption = TitleBarHeightOption.Tall;
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonForegroundColor = Color.FromArgb(255, 41, 41, 35);
            bar.ButtonInactiveForegroundColor = Color.FromArgb(255, 112, 106, 90);
            bar.ButtonHoverBackgroundColor = Color.FromArgb(255, 225, 215, 190);
            bar.ButtonPressedBackgroundColor = Color.FromArgb(255, 209, 197, 169);
            bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = bar.ButtonForegroundColor;
            AppWindow.Changed += (_, change) =>
            {
                if (change.DidSizeChange || change.DidPresenterChange) UpdateCaptionInset();
            };
        }
        ConsoleRoot.Loaded += ConsoleLoaded;
        Closed += (_, _) => { arrival?.Stop(); scan?.Stop(); };
    }

    private static BitmapImage ReadBitmap(string path)
    {
        using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var image = new BitmapImage();
        image.SetSource(stream);
        return image;
    }

    private void UpdateCaptionInset()
    {
        if (!ExtendsContentIntoTitleBar || ConsoleRoot.XamlRoot is not { } root) return;
        var bar = AppWindow.TitleBar;
        CaptionInset.Width = new GridLength(bar.RightInset / root.RasterizationScale);
        TitleBand.Padding = new Thickness(23 + bar.LeftInset / root.RasterizationScale, 0, 0, 0);
    }

    private void ConsoleLoaded(object sender, RoutedEventArgs args)
    {
        ConsoleRoot.Loaded -= ConsoleLoaded;
        UpdateCaptionInset();
        ConsoleRoot.XamlRoot.Changed += (_, _) => UpdateCaptionInset();
        if (!systemUi.AnimationsEnabled) return;

        arrival = new Storyboard();
        Reveal(arrival, TargetPlate, 0);
        Reveal(arrival, PreviewPlate, 35);
        Reveal(arrival, SettingsPlate, 65);
        Reveal(arrival, PositionPlate, 95);
        arrival.Begin();
        if (lastScanArea.HasValue) SweepPreview();
    }

    private static void Reveal(Storyboard animation, FrameworkElement panel, int delay)
    {
        var translate = new TranslateTransform();
        panel.RenderTransform = translate;
        AddTween(animation, translate, "Y", 11, 0, 360, delay);
        AddTween(animation, panel, "Opacity", .35, 1, 330, delay);
    }

    private static void AddTween(Storyboard animation, DependencyObject target, string property,
        double from, double to, int duration, int delay = 0)
    {
        var tween = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        tween.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
        if (delay > 0) tween.KeyFrames.Add(new DiscreteDoubleKeyFrame {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay)), Value = from });
        tween.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + duration)),
            Value = to, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Storyboard.SetTarget(tween, target);
        Storyboard.SetTargetProperty(tween, property);
        animation.Children.Add(tween);
    }

    private void UpdateScan(PixelRect area)
    {
        if (lastScanArea == area) return;
        lastScanArea = area;
        if (ConsoleRoot.IsLoaded && systemUi.AnimationsEnabled) SweepPreview();
    }

    private void SweepPreview()
    {
        scan?.Stop();
        scan = new Storyboard();
        AddTween(scan, ScanLine.RenderTransform, "Y", 0, Math.Max(0, GameArea.Height - 4), 520);
        AddTween(scan, ScanLine, "Opacity", .95, 0, 520);
        scan.Begin();
    }

    private void ToggleEditor_Click(object sender, RoutedEventArgs args)
    {
        var expanded = EditToggle.IsChecked == true;
        EditorFields.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        EditChevron.Glyph = expanded ? "\uE70E" : "\uE70D";
    }
}
