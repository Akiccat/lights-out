using System.Globalization;
using LightsOut.App.MonitorTools;
using LightsOut.Core;
using LightsOut.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace LightsOut.App;

public sealed partial class MonitorPanel : UserControl, IDisposable
{
    private readonly MonitorAdb adb = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly DisplayInfo? display;
    private readonly Microsoft.UI.WindowId owner;
    private readonly Queue<string> history = new();
    private bool working;
    private CancellationToken Token => lifetime.Token;

    internal MonitorPanel(DisplayInfo? display, Microsoft.UI.WindowId owner)
    {
        this.display = display;
        this.owner = owner;
        InitializeComponent();
        if (File.Exists(MonitorAdb.AddressFile))
        {
            try { Address.Text = JsonFiles.Read<string>(MonitorAdb.AddressFile); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        ShowInstallState();
        Loaded += (_, _) => Section.SelectedIndex = 0;
    }

    private void ShowInstallState()
    {
        Installer.Visibility = MonitorAdb.Installed ? Visibility.Collapsed : Visibility.Visible;
        ConnectButton.IsEnabled = Pair.IsEnabled = MonitorAdb.Installed;
    }

    private async Task WorkAsync(Func<Task> action)
    {
        if (working || lifetime.IsCancellationRequested) return;
        working = true;
        IsEnabled = false;
        try { await action(); }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        { Notice.Text = ex.Message; }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally { working = false; if (!lifetime.IsCancellationRequested) IsEnabled = true; }
    }

    private async void Discover_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        Notice.Text = "正在查找同一局域网的显示器…";
        var discovered = await MonitorDiscovery.FindAsync(Token);
        Found.ItemsSource = discovered;
        Found.Visibility = discovered.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (discovered.Length == 1) Found.SelectedIndex = 0;
        Notice.Text = discovered.Length == 0 ? "没有收到设备广播，可以手动输入显示器 IP。" : "选中显示器后点「连接」。";
    });

    private void Found_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Found.SelectedItem is NetworkDisplay device) Address.Text = device.Address.ToString();
    }

    private async void Install_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        Notice.Text = "正在下载并校验 Google 连接组件…";
        await MonitorAdb.InstallAsync(Token);
        ShowInstallState(); Notice.Text = "连接组件已就绪。";
    });

    private async void Connect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        Network.Header = "连接显示器";
        deviceKey = null;
        DisconnectButton.Visibility = Visibility.Collapsed;
        ToolsList.Children.Clear();
        Notice.Text = "正在连接。首次连接请在显示器上允许这台电脑调试。";
        var model = await adb.ConnectAsync(Address.Text, Token);
        JsonFiles.Write(MonitorAdb.AddressFile, adb.Device!);
        Network.Header = $"{model} · {adb.Device}";
        DisconnectButton.Visibility = Visibility.Visible;
        Network.IsExpanded = false;
        await RenderAsync();
    });

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        adb.Dispose();
        deviceKey = null;
        DisconnectButton.Visibility = Visibility.Collapsed;
        Network.Header = "连接显示器";
        await RenderAsync();
        Notice.Text = "已断开无线调试连接。";
    });

    private async void Pair_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        var code = PairCode.Password;
        PairCode.Password = "";
        await adb.PairAsync(PairAddress.Text, code, Token);
        Notice.Text = "配对成功。请在上方输入无线调试主页上的连接端口，再点「连接」。";
    });

    private async void Section_Changed(object sender, SelectionChangedEventArgs e) => await WorkAsync(RenderAsync);
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await WorkAsync(RenderAsync);

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap };
    private void Heading(string text) => ToolsList.Children.Add(new TextBlock { Text = text, FontSize = 16, Margin = new Thickness(0,5,0,0) });

    private Button ActionButton(string title, Func<Task> action)
    {
        var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        button.Click += async (_, _) => await WorkAsync(async () =>
        {
            try { await action(); Record(title); }
            catch (Exception ex) when (!lifetime.IsCancellationRequested)
            { Record(title + " · " + ex.Message); throw; }
        });
        return button;
    }

    private void Record(string operation)
    {
        if (history.Count == 150) history.Dequeue();
        history.Enqueue($"{DateTime.Now:HH:mm:ss}  {operation}");
    }

    private void Buttons(IEnumerable<(string Label, Func<Task> Action)> entries, int columns = 3)
    {
        var grid = new Grid { ColumnSpacing = 5, RowSpacing = 5 };
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        int index = 0;
        foreach (var item in entries)
        {
            if (index % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var b = ActionButton(item.Label, item.Action);
            Grid.SetColumn(b, index % columns); Grid.SetRow(b, index / columns);
            grid.Children.Add(b); index++;
        }
        if (index > 0) ToolsList.Children.Add(grid);
    }

    private void Range(string title, int min, int max, int current, Func<int, Task> apply)
    {
        var label = Label($"{title}  {current}");
        var slider = new Slider { Minimum = min, Maximum = max, Value = current, StepFrequency = 1,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, e) => label.Text = $"{title}  {e.NewValue:0}";
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(slider);
        var applyButton = ActionButton("应用", () => apply((int)Math.Round(slider.Value)));
        AutomationProperties.SetName(applyButton, "应用" + title);
        Grid.SetColumn(applyButton, 1); grid.Children.Add(applyButton);
        ToolsList.Children.Add(label); ToolsList.Children.Add(grid);
    }

    private async Task RenderAsync()
    {
        ToolsList.Children.Clear();
        Notice.Text = "正在读取…";
        if (adb.Device == null)
        {
            if (Section.SelectedIndex == 0 && display != null)
            {
                try
                {
                    var values = await Task.Run(() => MonitorPicture.Read(display), Token);
                    foreach (var (name, brightness, value) in new[] { ("亮度",true,values.Brightness), ("对比度",false,values.Contrast) })
                    {
                        if (value == null) continue;
                        Range(name, (int)value.Min, (int)value.Max, (int)value.Current, async target =>
                        {
                            var read = await Task.Run(() => MonitorPicture.Set(display, brightness, (uint)target), Token);
                            await RenderAsync();
                            Notice.Text = $"{name} · 显示器回读 {read.Current}";
                        });
                    }
                    Notice.Text = ToolsList.Children.Count > 0 ? "通过显示线调节当前目标屏。" :
                        "当前连接未返回 DDC/CI 亮度或对比度。连接无线调试后可使用屏上菜单。";
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { Notice.Text = ex.Message; }
            }
            else Notice.Text = "连接显示器后即可使用这一页。";
            return;
        }

        Notice.Text = "";
        int page = Section.SelectedIndex;
        if (page is 0 or 1)
        {
            var fields = page == 0 ? PictureSettings.Picture : PictureSettings.Game;
            Dictionary<string,int> values;
            try { values = await PictureSettings.ReadAsync(adb, fields, Token); }
            catch (IOException ex) { values = []; Notice.Text = ex.Message; }
            foreach (var field in fields)
                if (values.TryGetValue(field.Key, out int current)) Setting(field, current);
            if (page == 0)
            {
                try { await AddPicturePresetsAsync(values); }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                { Notice.Text = $"手动预设读取失败。{ex.Message}"; }
            }
        }
        if (page is 0 or 1 or 2)
        {
            Heading("在显示器菜单中调节");
            var entries = page switch { 0 => DisplayMenu.Picture, 1 => DisplayMenu.Games, _ => DisplayMenu.Lights };
            string[] group = page switch { 0 => ["画面设置","图像设置","画面","图像"], 1 => ["游戏设置","游戏辅助","游戏模式","游戏"], _ => ["屏幕灯","氛围灯","灯光设置","炫彩灯"] };
            Buttons(entries.Where(s => s.Label != "恢复画面默认值").Select(s => (s.Label, (Func<Task>)(() => NavigateAsync(group, s.Names)))), 3);
            if (page == 0) ConfirmButton("恢复画面默认值", "显示器的当前画面模式将恢复出厂参数。", () => NavigateAsync(group, ["恢复默认", "恢复默认值", "恢复默认设置"]));
            MenuButtons();
        }
        else if (page == 3) await SourcesAsync();
        else if (page == 4) { Heading("显示器遥控器"); Remote(); }
        else if (page == 5) await DeviceToolsAsync();
    }

    private void Setting(PictureControl field, int current)
    {
        async Task Apply(int value)
        {
            var read = await PictureSettings.WriteAsync(adb, field, value, Token);
            await RenderAsync();
            Notice.Text = $"{field.Label} · 设备设置回读 {field.Choices?.Where(c => c.Value == read).Select(c => c.Label).FirstOrDefault() ?? read.ToString()}";
        }
        if (field.Choices == null)
        {
            if (field.Accepts(current)) Range(field.Label, field.Min, field.Max, current, Apply);
            return;
        }
        var choice = new ComboBox { Header = field.Label, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in field.Choices) choice.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        choice.SelectedItem = choice.Items.Cast<ComboBoxItem>().SingleOrDefault(x => (int)x.Tag == current);
        choice.PlaceholderText = $"设备值 {current}";
        choice.SelectionChanged += async (_, _) =>
        {
            if (choice.SelectedItem is ComboBoxItem item)
                await WorkAsync(async () => { try { await Apply((int)item.Tag); } catch { await RenderAsync(); throw; } });
        };
        ToolsList.Children.Add(choice);
    }

    private async Task NavigateAsync(string[] groups, string[] names)
    {
        Notice.Text = "正在读取显示器自带菜单…";
        bool found;
        try { found = await DisplayMenu.NavigateAsync(adb, groups, names, Token); }
        catch (IOException) { ToolsList.Children.Clear(); Remote(); throw; }
        await ShowMenuAsync();
        Notice.Text = found ? "已在显示器上选择该项。请选择屏上选项或用方向键调整。" :
            "当前菜单中未找到该项。可使用下方方向键，在显示器上选择固件提供的选项。";
    }

    private void MenuButtons() => Buttons([
        ("打开菜单", () => KeyAsync("MENU", true)), ("读取屏上选项", ShowMenuAsync), ("方向键", () => { ToolsList.Children.Clear(); Remote(); return Task.CompletedTask; })]);

    private async Task ShowMenuAsync()
    {
        ToolsList.Children.Clear();
        Remote();
        Notice.Text = "正在读取屏上选项…";
        var nodes = await DisplayMenu.ReadAsync(adb, Token);
        if (nodes.Count == 0) { Notice.Text = "固件没有公开当前菜单的文字。请看显示器，用方向键和确定键操作。"; return; }
        Heading("屏上选项");
        Buttons(nodes.Select(node => (node.Selected ? "✓ " + node.Label : node.Label,
            (Func<Task>)(async () =>
            {
                await DisplayMenu.SelectAsync(adb, node, Token);
                await Task.Delay(300, Token);
                await ShowMenuAsync();
            }))), 2);
        Notice.Text = "已读取当前菜单。";
    }

    private async Task KeyAsync(string key, bool readMenu = false)
    {
        await adb.ShellAsync(["input", "keyevent", "KEYCODE_" + key], Token);
        if (readMenu) { await Task.Delay(300, Token); await ShowMenuAsync(); }
        else Notice.Text = "已发送遥控按键。";
    }

    private void Remote()
    {
        Buttons([("菜单", () => KeyAsync("MENU")), ("↑", () => KeyAsync("DPAD_UP")), ("返回", () => KeyAsync("BACK")),
            ("←", () => KeyAsync("DPAD_LEFT")), ("确定", () => KeyAsync("DPAD_CENTER")), ("→", () => KeyAsync("DPAD_RIGHT")),
            ("主页", () => KeyAsync("HOME")), ("↓", () => KeyAsync("DPAD_DOWN")), ("电源", () => KeyAsync("POWER")),
            ("音量 −", () => KeyAsync("VOLUME_DOWN")), ("静音", () => KeyAsync("VOLUME_MUTE")), ("音量 +", () => KeyAsync("VOLUME_UP"))]);
        Buttons([("读取屏上选项", ShowMenuAsync), ("返回工具分类", RenderAsync)], 2);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        adb.Dispose();
    }
}
