using System.Numerics;
using LightsOut.App.MonitorTools;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using global::Windows.UI;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    // The placeholder and the live view follow the same field order, even when
    // the firmware reports only a subset of the controls.
    private static readonly string[] BrightnessFields =
    [
        "picture_mode", "picture_backlight", "tv_picture_light_sensor", "picture_brightness",
        "picture_contrast", "picture_sharpness", "tv_picture_video_local_dimming"
    ];
    private static readonly string[] ColorFields =
        ["picture_color_temperature", "tv_picture_video_color_space", "picture_saturation", "picture_hue"];

    // Fields can be omitted by the device, so match by name, never by index.
    private readonly Dictionary<string, Func<FrameworkElement?>> pendingValues = [];
    private Func<string, Border>? loadingSlider;
    private Action? showPictureTail;

    private void ClearPlaceholders()
    {
        pendingValues.Clear();
        loadingSlider = null;
        showPictureTail = null;
        LoadingRows.Visibility = Visibility.Collapsed;
        LoadingRows.Children.Clear();
        LoadingRows.Margin = new Thickness(0);
    }

    // Custom temperature is known only after the first read. Reserve its three
    // rows during the second read, without showing RGB on other temperature modes.
    private async Task ShowGainsAsync(Func<Task<Dictionary<string, int>>> read)
    {
        var host = sectionHost!;
        var group = new StackPanel { Spacing = host.Spacing };
        var pending = new StackPanel { Spacing = host.Spacing, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(pending, AccessibilityView.Raw);
        if (loadingSlider != null)
            foreach (var gain in PictureSettings.ColorGain) pending.Children.Add(loadingSlider(gain.Label));
        group.Children.Add(pending);
        host.Children.Add(group);
        // Fade the container once. A fast reply can replace the bars mid-fade
        // without restarting the entrance or flashing fully opaque labels.
        if (systemUi.AnimationsEnabled)
        {
            var visual = ElementCompositionPreview.GetElementVisual(group);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(260);
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, visual.Compositor.CreateCubicBezierEasingFunction(new(.3f, 0), new(.3f, 1)));
            visual.StartAnimation("Opacity", fade);
        }
        try
        {
            var gains = await read();
            sectionHost = group;
            foreach (var field in PictureSettings.ColorGain)
                if (gains.TryGetValue(field.Key, out var gain)) Setting(field, gain);
        }
        finally
        {
            sectionHost = host;
            group.Children.Remove(pending);
            if (group.Children.Count == 0) host.Children.Remove(group);
        }
    }

    // Real controls are appended to ToolsList in order. Remove only the part
    // that arrived, including any optional rows skipped by this device.
    private void RevealThrough(string title)
    {
        var rows = LoadingRows.Children;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not FrameworkElement { Tag: string key } ||
                (key != title && !title.StartsWith(key + " · ", StringComparison.Ordinal))) continue;
            if (key == "色彩" && showPictureTail is { } append)
            {
                showPictureTail = null;
                append();
            }
            for (int j = 0; j <= i; j++) rows.RemoveAt(0);
            if (rows.Count == 0) ClearPlaceholders();
            else LoadingRows.Margin = new Thickness(0, ToolsList.Spacing, 0, 0);
            return;
        }
    }

    // Keep the editor in its normal cell and let input pass through the fade.
    private static void RevealValue(Grid row, FrameworkElement editor, FrameworkElement bar, int delay)
    {
        bar.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(bar, AccessibilityView.Raw);
        // Underlay the editor so its opacity isn't multiplied by the outgoing
        // bar. Hide it before the first layout pass, including a slow first frame.
        row.Children.Insert(row.Children.IndexOf(editor), bar);
        var live = ElementCompositionPreview.GetElementVisual(editor);
        live.Opacity = 0;
        row.Loaded += Start;

        void Start(object sender, RoutedEventArgs args)
        {
            row.Loaded -= Start;
            var shimmer = ElementCompositionPreview.GetElementVisual(bar);
            var compositor = live.Compositor;
            var layer = compositor.CreateContainerVisual();
            var shadows = new List<DropShadow>();
            // Use the rendered glyphs, including the selected item in a picker
            // and the individual digits in the readout. Leave the slider alone.
            void AddInk(DependencyObject node)
            {
                if (node is Slider or IconElement or UIElement { Visibility: Visibility.Collapsed }) return;
                if (node is TextBlock text)
                {
                    if (text.ActualWidth <= 0 || text.ActualHeight <= 0 || string.IsNullOrWhiteSpace(text.Text)
                        || text.Foreground is not SolidColorBrush ink) return;
                    var at = text.TransformToVisual(row).TransformPoint(default);
                    var shadow = compositor.CreateDropShadow();
                    shadow.Color = ink.Color;
                    shadow.Mask = text.GetAlphaMask();
                    var glyph = compositor.CreateSpriteVisual();
                    glyph.Size = new Vector2((float)text.ActualWidth, (float)text.ActualHeight);
                    glyph.Offset = new Vector3((float)at.X, (float)at.Y, 0);
                    glyph.Shadow = shadow;
                    layer.Children.InsertAtTop(glyph);
                    shadows.Add(shadow);
                    return;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) AddInk(VisualTreeHelper.GetChild(node, i));
            }
            AddInk(editor);
            ElementCompositionPreview.SetElementChildVisual(row, layer);

            // One continuous ease through the handoff. The soft glyphs peak
            // while the spectrum is still visible and settle behind the ink.
            var dissolve = compositor.CreateCubicBezierEasingFunction(new(.39f, 0), new(.32f, 1));
            var focus = compositor.CreateCubicBezierEasingFunction(new(.27f, 0), new(.25f, 1));
            ScalarKeyFrameAnimation Tween(float from, float to, CompositionEasingFunction easing)
            {
                var animation = compositor.CreateScalarKeyFrameAnimation();
                animation.Duration = TimeSpan.FromMilliseconds(560);
                animation.DelayTime = TimeSpan.FromMilliseconds(delay);
                animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                animation.InsertKeyFrame(0, from);
                animation.InsertKeyFrame(1, to, easing);
                return animation;
            }

            var glow = Tween(0, 0, dissolve);
            glow.InsertKeyFrame(.35f, .84f, focus);
            var blur = Tween(10, 0, focus);
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            shimmer.StartAnimation("Opacity", Tween(1, 0, dissolve));
            live.StartAnimation("Opacity", Tween(0, 1, dissolve));
            layer.StartAnimation("Opacity", glow);
            foreach (var shadow in shadows) shadow.StartAnimation("BlurRadius", blur);
            batch.Completed += (_, _) =>
            {
                live.Opacity = 1;
                ElementCompositionPreview.SetElementChildVisual(row, null);
                row.Children.Remove(bar);
            };
            batch.End();
        }
    }

    private void ShowPlaceholders()
    {
        ClearPlaceholders();
        if (!panelVisible || !Connected || CurrentSection == MonitorSection.Remote) return;

        var fallback = (SolidColorBrush)Application.Current.Resources["HairlineBrush"];
        Brush fill = systemUi.AnimationsEnabled
            ? new SpectrumBrush(ElementCompositionPreview.GetElementVisual(LoadingRows).Compositor, fallback.Color, repeat: true)
            : fallback;

        var radius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        Border Bar(double height, double width = double.NaN) => new()
        {
            Background = fill, Height = height, Width = width, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Math.Min(height / 2, radius.TopLeft))
        };

        void Pending(string title, FrameworkElement element)
        {
            element.Tag = title;
            LoadingRows.Children.Add(element);
        }

        Border ValueRow(string title, Func<FrameworkElement> shape, bool reading = false, bool picker = false)
        {
            var value = shape();
            bool shown = false;
            value.Loaded += (_, _) => shown = true;
            // A detached section can still own its XAML children. Reuse the
            // brush and layout without reparenting anything from that tree.
            pendingValues[title] = () =>
            {
                if (!shown) return null;
                var overlay = shape();
                overlay.Width = value.Width;
                overlay.HorizontalAlignment = value.HorizontalAlignment;
                Grid.SetColumn(overlay, Grid.GetColumn(value));
                Grid.SetColumnSpan(overlay, Grid.GetColumnSpan(value));
                Grid.SetRow(overlay, Grid.GetRow(value));
                return overlay;
            };
            return CreateRow(title, value, reading, picker);
        }

        Border SliderRow(string title) => ValueRow(title, () =>
        {
            var value = Bar(14, 30);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            return SliderLayout(Bar((double)PageRoot.Resources["SliderTrackThemeHeight"]), value);
        });

        Border Field(PictureControl field) => field.Choices == null
            ? SliderRow(field.Label) : ValueRow(field.Label, () => Bar(32), picker: true);

        void Group(string title, params string[] keys)
        {
            var group = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 6) };
            group.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["SectionBrush"],
                CornerRadius = radius,
                Padding = new Thickness(16, 9, 16, 9),
                Child = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SectionTitleTextStyle"] }
            });
            var fields = new StackPanel { Spacing = 4, Padding = new Thickness(2, 4, 2, 6) };
            foreach (string key in keys)
                fields.Children.Add(Field(PictureSettings.Picture.Single(field => field.Key == key)));
            group.Children.Add(fields);
            Pending(title, group);
        }

        void Reading(string title, int width) => Pending(title, ValueRow(title, () => Bar(14, width), reading: true));

        void Keys(string title, int count)
        {
            var group = new StackPanel { Spacing = ToolsList.Spacing };
            group.Children.Add(CreateHeading(title, LoadingRows.Children.Count == 0));
            var buttons = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
            for (int i = 0; i < count; i++) buttons.Children.Add(Bar(42));
            ArrangeButtons(buttons, count);
            group.Children.Add(buttons);
            Pending(title, group);
        }

        switch (CurrentSection)
        {
            case MonitorSection.Picture:
                loadingSlider = SliderRow;
                Group("画面与亮度", BrightnessFields);
                Group("色彩", ColorFields);
                // Wait until the optional RGB rows have a known location so
                // the next section doesn't appear and then jump down three rows.
                showPictureTail = () =>
                {
                    Group("运动与响应", "picture_dynamic_definition", PictureSettings.Response.Key,
                        PictureSettings.Memc, PictureSettings.Mode320.Key, PictureSettings.FreeSync.Key);
                    Pending("恢复当前模式默认值", Bar(34));
                };
                break;
            case MonitorSection.Connection:
                Reading("安装状态", 66);
                Reading("组件通信", 50);
                Reading("组件版本", 90);
                Reading("保活状态", 148);
                Reading("画质读取工具", 66);
                break;
            case MonitorSection.Games:
                foreach (var field in PictureSettings.Game) Pending(field.Label, Field(field));
                break;
            case MonitorSection.Light:
                Pending(MonitorLight.Mode.Label, Field(MonitorLight.Mode));
                Pending(MonitorLight.Illumination.Label, Field(MonitorLight.Illumination));
                Pending(MonitorLight.Temperature.Label, Field(MonitorLight.Temperature));
                break;
            case MonitorSection.Sources:
                Keys("信号源", Sources.Length);
                Keys("声音输出", MonitorSound.Outputs.Length);
                Keys("音量", 3);
                Pending("媒体音量", SliderRow("媒体音量"));
                break;
            case MonitorSection.Maintenance:
                Pending("显示器系统界面", CreateHeading("显示器系统界面", true));
                Reading("当前界面尺寸", 150);
                Pending("ADB 保活", CreateHeading("ADB 保活", false));
                Reading("保活", 84);
                Pending("检测间隔（秒）", ValueRow("检测间隔（秒）", () => Bar(32), picker: true));
                Reading("当前状态", 96);
                Reading("开机与自愈", 148);
                Reading("恢复能力", 128);
                break;
            case MonitorSection.Presets:
                var list = new StackPanel { Spacing = 6 };
                var details = new StackPanel { Spacing = 15 };
                for (int i = 0; i < 3; i++) list.Children.Add(Bar(36));
                details.Children.Add(Bar(18, 114));
                details.Children.Add(Bar(12));
                details.Children.Add(Bar(12));
                Pending("预设", SplitViewRow(list, details, 242));
                break;
        }
        LoadingRows.Visibility = Visibility.Visible;
    }
}

// A page of placeholders shares one looping brush. The sidebar uses a single
// pass with the selected item's own background at both ends of the spectrum.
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
