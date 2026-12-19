using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    private static Style PrimaryAction => (Style)Application.Current.Resources["PrimaryButtonStyle"];

    private void ConfigurePageLayout()
    {
        Notice.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            Notice.Visibility = string.IsNullOrWhiteSpace(Notice.Text) ? Visibility.Collapsed : Visibility.Visible);
        PageRoot.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 630;
            PageRoot.Padding = compact ? new Thickness(22, 24, 22, 0) : new Thickness(42, 34, 42, 0);
            DeviceIllustration.Width = compact ? 78 : 110;
            DeviceIllustration.Height = compact ? 54 : 76;
        };
        PageHeading.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 350;
            DiscoveryActions.Orientation = e.NewSize.Width < 480 ? Orientation.Vertical : Orientation.Horizontal;
            Grid.SetColumnSpan(PageTitle, stacked ? 2 : 1);
            Grid.SetRow(HeaderActions, stacked ? 1 : 0);
            Grid.SetColumn(HeaderActions, stacked ? 0 : 1);
            Grid.SetColumnSpan(HeaderActions, stacked ? 2 : 1);
            HeaderActions.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        };
        DeviceRow.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 362;
            DeviceIllustration.Visibility = e.NewSize.Width < 296 ? Visibility.Collapsed : Visibility.Visible;
            DeviceRow.ColumnSpacing = e.NewSize.Width < 296 ? 0 : 18;
            Grid.SetColumnSpan(DeviceName, stacked ? 2 : 1);
            Grid.SetRow(ConnectedSummary, stacked ? 1 : 0);
            Grid.SetColumn(ConnectedSummary, stacked ? 1 : 2);
            ConnectedSummary.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        };
    }

    private TextBlock Hint(string text) => new()
    {
        Text = text,
        Style = (Style)PageRoot.Resources["MonitorHintStyle"],
        TextWrapping = TextWrapping.Wrap
    };

    private static StackPanel ActionRow(params Button[] buttons)
    {
        var row = new StackPanel { Spacing = 10, Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var button in buttons) row.Children.Add(button);
        row.SizeChanged += (_, e) => row.Orientation =
            e.NewSize.Width < (row.Children.Count > 2 ? 416 : 310) ? Orientation.Vertical : Orientation.Horizontal;
        return row;
    }

    // Keep each pane's controls alive when the window becomes too narrow for two columns.
    private static Grid SplitViewRow(FrameworkElement first, FrameworkElement second, double firstWidth)
    {
        var grid = new Grid();
        var leading = new ColumnDefinition();
        grid.ColumnDefinitions.Add(leading);
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(first);
        grid.Children.Add(second);
        Grid.SetColumn(second, 1);
        grid.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < firstWidth + 366;
            leading.Width = new GridLength(stacked ? 0 : firstWidth);
            grid.ColumnSpacing = stacked ? 0 : 30;
            grid.RowSpacing = stacked ? 18 : 0;
            Grid.SetColumn(first, stacked ? 1 : 0);
            Grid.SetRow(second, stacked ? 1 : 0);
        };
        return grid;
    }

    private StackPanel Remote()
    {
        var handset = new StackPanel { Spacing = 16, MaxWidth = 304, VerticalAlignment = VerticalAlignment.Top };
        var face = new StackPanel { Spacing = 12 };
        var shell = new Border
        {
            Background = (Brush)Application.Current.Resources["GraphiteBrush"],
            Padding = new Thickness(20, 16, 20, 20), CornerRadius = new CornerRadius(28), Child = face
        };
        handset.Children.Add(shell);

        var top = new Grid();
        var stripes = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(12, 0, 0, 0),
            RenderTransform = new SkewTransform { AngleX = -20 }, HorizontalAlignment = HorizontalAlignment.Left
        };
        foreach (var color in new[] { "BrickBrush", "AmberBrush", "SageBrush" })
            stripes.Children.Add(new Border { Width = 8, Height = 16, Background = (Brush)Application.Current.Resources[color] });
        top.Children.Add(stripes);
        var power = ActionButton("电源", () => KeyAsync("POWER"));
        power.Style = PrimaryAction;
        power.HorizontalAlignment = HorizontalAlignment.Right;
        power.CornerRadius = new CornerRadius(18);
        top.Children.Add(power);
        face.Children.Add(top);

        var dial = new Grid { Height = 196, Width = 196 };
        face.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)Application.Current.Resources["InkBrush"],
            BorderBrush = (Brush)Application.Current.Resources["MutedBrush"],
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(100), Child = dial
        });
        void Direction(string label, string key, string glyph, HorizontalAlignment x, VerticalAlignment y)
        {
            var button = ActionButton(label, () => KeyAsync(key));
            AutomationProperties.SetName(button, label);
            button.Content = new FontIcon { Glyph = glyph, FontSize = 18 };
            button.HorizontalAlignment = x;
            button.VerticalAlignment = y;
            button.Width = x == HorizontalAlignment.Center ? 82 : 54;
            button.Height = y == VerticalAlignment.Center ? 82 : 54;
            button.CornerRadius = new CornerRadius(28);
            button.BorderThickness = button.Padding = new Thickness(0);
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = (Brush)Application.Current.Resources["SurfaceBrush"];
            dial.Children.Add(button);
        }
        Direction("向上", "DPAD_UP", "\uE70E", HorizontalAlignment.Center, VerticalAlignment.Top);
        Direction("向左", "DPAD_LEFT", "\uE76B", HorizontalAlignment.Left, VerticalAlignment.Center);
        var ok = ActionButton("确定", () => KeyAsync("DPAD_CENTER"));
        ok.Width = ok.Height = 76;
        ok.CornerRadius = new CornerRadius(38);
        ok.Background = (Brush)Application.Current.Resources["AmberBrush"];
        dial.Children.Add(ok);
        Direction("向右", "DPAD_RIGHT", "\uE76C", HorizontalAlignment.Right, VerticalAlignment.Center);
        Direction("向下", "DPAD_DOWN", "\uE70D", HorizontalAlignment.Center, VerticalAlignment.Bottom);
        face.Children.Add(ButtonGrid([("返回", () => KeyAsync("BACK")), ("主页", () => KeyAsync("HOME")), ("菜单", () => KeyAsync("MENU"))], 3, compact: true));
        face.Children.Add(ButtonGrid([("音量 −", () => KeyAsync("VOLUME_DOWN")), ("静音", () => KeyAsync("VOLUME_MUTE")), ("音量 +", () => KeyAsync("VOLUME_UP"))], 3, compact: true));
        handset.Children.Add(ButtonGrid([("读取屏上选项", ShowMenuAsync), ("返回工具分类", RenderAsync)], 2));
        ToolsList.Children.Add(handset);
        return handset;
    }
}
