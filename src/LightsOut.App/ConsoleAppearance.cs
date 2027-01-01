using LightsOut.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using global::Windows.UI;
using global::Windows.UI.ViewManagement;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private readonly UISettings systemUi = new();
    private Storyboard? arrival;

    private void ConfigureConsole()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        AppWindow.SetIcon(Path.Combine(assets, "LightsOut.ico"));
        TitleMark.Source = ReadBitmap(Path.Combine(assets, "Eclipse.png"));
        SizeDiagram.MarkerSource = ReadBitmap(Path.Combine(assets, "LogoStar.png"));

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var bar = AppWindow.TitleBar;
            // Avoid reading caption metrics during a minimize/restore notification.
            bar.ExtendsContentIntoTitleBar = true;
            bar.PreferredHeightOption = TitleBarHeightOption.Tall;
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonForegroundColor = Color.FromArgb(255, 246, 234, 215);
            bar.ButtonInactiveForegroundColor = Color.FromArgb(255, 184, 175, 165);
            bar.ButtonHoverBackgroundColor = Color.FromArgb(255, 84, 77, 70);
            bar.ButtonPressedBackgroundColor = Color.FromArgb(255, 64, 58, 54);
            bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = bar.ButtonForegroundColor;
        }
        // A cold launch can spend several seconds waiting for a game window.
        // Acknowledge the click here without starting the game's perimeter animation early.
        const string disabledFill = "AccentButtonBackgroundDisabled";
        var background = (SolidColorBrush)ApplyButton.Resources[disabledFill];
        var launchSweep = new SpectrumBrush(ElementCompositionPreview.GetElementVisual(ApplyButton).Compositor, background.Color);
        ApplyButton.Resources[disabledFill] = launchSweep;
        CancelGameWait.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (CancelGameWait.Visibility == Visibility.Visible && systemUi.AnimationsEnabled) launchSweep.Play();
        });
        ConsoleRoot.SizeChanged += (_, e) =>
        {
            Wordmark.Visibility = e.NewSize.Width < 530 ? Visibility.Collapsed : Visibility.Visible;
            // 只随主窗口调整上限，切换分类时由列表吸收行数和说明文字的高度差。
            SizeOptions.MaxHeight = Math.Max(190, e.NewSize.Height - 96);
            SizeOptions.MaxWidth = Math.Max(280, e.NewSize.Width - 60);
            DisplayOptions.MaxWidth = Math.Max(240, e.NewSize.Width - 60);
            PositionOptions.MaxWidth = Math.Max(240, e.NewSize.Width - 60);
        };
        DecisionPanel.SizeChanged += (_, e) => LaunchActions.Orientation =
            e.NewSize.Width < 442 ? Orientation.Vertical : Orientation.Horizontal;
        CommandDeck.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 345;
            Grid.SetColumn(SecondaryActions, stacked ? 0 : 1);
            Grid.SetRow(SecondaryActions, stacked ? 1 : 0);
            CancelGameWait.Margin = PauseButton.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 0, 0);
        };
        ScaleWorkspace.SizeChanged += (_, e) => ArrangeWorkspace(e.NewSize.Width);
        SizeFlyout.Opened += (_, _) =>
        {
            if (Presets.SelectedItem is { } current) Presets.ScrollIntoView(current);
        };
        // Let the list finish its selection event before closing the picker.
        Presets.ItemClick += (_, _) => DispatcherQueue.TryEnqueue(() => SizeFlyout.Hide());
        ConsoleRoot.Loaded += ConsoleLoaded;
        Closed += (_, _) => arrival?.Stop();
    }

    private void ArrangeWorkspace(double width)
    {
        bool narrow = width < 760;
        bool compact = width < 920;
        // 让滚动内容始终占满视口，左右用相同的内边距限制工作区宽度。
        double gutter = Math.Max(compact ? 24 : 48, (width - (narrow ? 464 : 892)) / 2);
        Body.Padding = new Thickness(gutter, compact ? 22 : 32, gutter, compact ? 24 : 32);
        Body.ColumnSpacing = narrow ? 0 : compact ? 32 : 52;
        RightCol.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(ScalingChoice, narrow ? 1 : 0);
        Grid.SetColumn(ScalingChoice, narrow ? 0 : 1);
        ScalingChoice.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        PageHeader.RowSpacing = narrow ? 10 : 0;
        PageHeader.Margin = new Thickness(0, 0, 0, narrow ? 14 : 26);
        Grid.SetColumn(Inputs, narrow ? 0 : 1);
        Inputs.Spacing = compact ? 14 : 20;

        // 单列时先选参数，再预览，操作按钮始终放在最后。
        Grid.SetRow(PreviewPlate, narrow ? 2 : 1);
        Grid.SetRowSpan(PreviewPlate, narrow ? 1 : 2);
        PreviewPlate.Margin = narrow ? new Thickness(0, 22, 0, 0) : new Thickness(0);
        Readout.Margin = new Thickness(0, narrow ? 12 : 22, 0, 0);
        RequestSize.FontSize = compact ? 19 : 23;
        Grid.SetColumn(CommandDeck, narrow ? 0 : 1);
        Grid.SetRow(CommandDeck, narrow ? 3 : 2);
    }

    private void ShowGamePicker(bool firstLaunch)
    {
        Games.Visibility = firstLaunch ? Visibility.Collapsed : Visibility.Visible;
        ChooseGame.Margin = firstLaunch ? new Thickness(0) : new Thickness(10, 0, 0, 0);
        Grid.SetColumn(ChooseGame, firstLaunch ? 0 : 1);
        Grid.SetColumnSpan(ChooseGame, firstLaunch ? 2 : 1);
    }

    private void ShowSelection(string preset, DisplayInfo? display)
    {
        PresetSummary.Text = preset;
        if (display == null) { DisplaySummary.Text = "选择显示器"; return; }
        var screen = display.IsPrimary ? "主屏" : display.DeviceName.Split('\\').Last();
        DisplaySummary.Text = $"{screen}  ·  {display.Bounds.Width} × {display.Bounds.Height}  ·  {Diagonal.Text} 英寸";
    }

    private static BitmapImage ReadBitmap(string path)
    {
        using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var image = new BitmapImage();
        image.SetSource(stream);
        return image;
    }

    private void ConsoleLoaded(object sender, RoutedEventArgs args)
    {
        ConsoleRoot.Loaded -= ConsoleLoaded;
        void UpdateDiagram() => SizeDiagram.SetActive(
            ScaleWorkspace.Visibility == Visibility.Visible && GameArea.Visibility == Visibility.Visible);
        ScaleWorkspace.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDiagram());
        GameArea.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDiagram());
        UpdateDiagram();
        RevealWhenShown(ScaleWorkspace);
        RevealWhenShown(WallpaperNotice, WallpaperPanel);
        RevealWhenShown(LaunchDecision, DecisionPanel);
        RevealWhenShown(EditorFields);
        if (!systemUi.AnimationsEnabled) return;

        arrival = new Storyboard();
        Reveal(arrival, PageHeader, 0);
        Reveal(arrival, PreviewPlate, 35);
        Reveal(arrival, Inputs, 65);
        Reveal(arrival, CommandDeck, 90);
        arrival.Begin();
    }

    private void RevealWhenShown(FrameworkElement element, FrameworkElement? content = null)
    {
        Storyboard? animation = null;
        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            animation?.Stop();
            if (element.Visibility != Visibility.Visible || !systemUi.AnimationsEnabled) return;
            animation = new Storyboard();
            Reveal(animation, content ?? element, 0);
            animation.Begin();
        });
    }

    private static void Reveal(Storyboard animation, FrameworkElement panel, int delay)
    {
        var transform = new CompositeTransform();
        panel.RenderTransform = transform;
        panel.RenderTransformOrigin = new(.5, .7);
        AddTween(animation, transform, "TranslateY", 16, 0, 380, delay);
        AddTween(animation, transform, "ScaleX", .96, 1, 380, delay);
        AddTween(animation, transform, "ScaleY", .92, 1, 380, delay);
        AddTween(animation, panel, "Opacity", .22, 1, 310, delay);
    }

    internal static void AddTween(Storyboard animation, DependencyObject target, string property,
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

    private void ToggleEditor_Click(object sender, RoutedEventArgs args)
    {
        var expanded = EditToggle.IsChecked == true;
        EditorFields.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        EditChevron.Glyph = expanded ? "\uE70E" : "\uE70D";
    }
}
