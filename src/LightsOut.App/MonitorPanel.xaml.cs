using Microsoft.UI.Xaml.Input;
using Windows.System;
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
    private static readonly string WiredChoice = Path.Combine(ProductPaths.Root, "local", "monitor", "wired-display.json");
    private DisplayInfo? display;
    private string? wiredDeviceId;
    private string? wirelessModel, lastAddress;
    private bool selectingDisplay;
    private ContentDialog? openDialog;
    private readonly Microsoft.UI.WindowId owner;
    private readonly Queue<string> history = new();
    private bool working;
    private CancellationToken Token => lifetime.Token;

    internal MonitorPanel(Microsoft.UI.WindowId owner)
    {
        this.owner = owner;
        InitializeComponent();
        InitializeConnectionMonitoring();
        if (File.Exists(MonitorAdb.AddressFile))
        {
            try { Address.Text = lastAddress = JsonFiles.Read<string>(MonitorAdb.AddressFile); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        if (File.Exists(WiredChoice))
        {
            try { wiredDeviceId = JsonFiles.Read<string>(WiredChoice); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        ShowInstallState();
        Loaded += FirstLoad;
        PageRoot.SizeChanged += (_, e) => ConnectionLabel.Visibility = e.NewSize.Width < 650 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= FirstLoad;
        try { LoadWiredDisplays(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
        Section.SelectedIndex = 0;
    }

    private void LoadWiredDisplays()
    {
        selectingDisplay = true;
        try
        {
            var devices = DesktopCatalog.Displays();
            display = devices.FirstOrDefault(d => d.DeviceId == (wiredDeviceId ?? display?.DeviceId))
                ?? devices.FirstOrDefault(d => d.IsPrimary) ?? devices.FirstOrDefault();
            var items = devices.Select(d => new ComboBoxItem { Tag = d,
                Content = $"{d.FriendlyName} · {d.Bounds.Width} × {d.Bounds.Height} · {d.DeviceName.Split('\\').Last()}" }).ToArray();
            WiredDisplays.ItemsSource = items;
            WiredDisplays.SelectedItem = items.FirstOrDefault(i => ((DisplayInfo)i.Tag).DeviceId == display?.DeviceId);
        }
        finally { selectingDisplay = false; }
        ShowDevice();
    }

    private void ShowDevice()
    {
        DeviceTitle.Text = adb.Device != null ? wirelessModel ?? "无线显示器" : display?.FriendlyName ?? "未选择显示器";
        DeviceDetail.Text = adb.Device != null ? $"无线调试已连接 · {adb.Device}" :
            display != null ? $"显示线 · {display.Bounds.Width} × {display.Bounds.Height} · {display.DeviceName.Split('\\').Last()}" : "打开连接设置选择设备";
        if (WaitingToReconnect)
        {
            DeviceTitle.Text = "无线连接已中断";
            DeviceDetail.Text = $"正在等待 {monitoredAddress} 恢复 ADB";
        }
        Reconnect.Visibility = adb.Device == null && MonitorAdb.Installed && !string.IsNullOrWhiteSpace(lastAddress)
            ? Visibility.Visible : Visibility.Collapsed;
        if (lastAddress != null) ToolTipService.SetToolTip(Reconnect, lastAddress);
        WiredDisplays.IsEnabled = adb.Device == null && !WaitingToReconnect;
        DisconnectButton.Visibility = adb.Device != null || WaitingToReconnect ? Visibility.Visible : Visibility.Collapsed;
        CheckCompanion.IsEnabled = InstallCompanion.IsEnabled = adb.Device != null;
        if (adb.Device == null) CompanionStatus.Text = "连接显示器后可检测。";
    }

    private async void ConnectionSettings_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        if (Network.Visibility == Visibility.Collapsed)
        {
            var previous = display?.DeviceId;
            LoadWiredDisplays();
            Network.Visibility = Visibility.Visible;
            PageScroll.ChangeView(null, 0, null, true);
            if (adb.Device == null && previous != display?.DeviceId) await RenderAsync();
            if (adb.Device != null) await DetectCompanionAsync();
        }
        else Network.Visibility = Visibility.Collapsed;
    });

    private async void WiredDisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (selectingDisplay || adb.Device != null || WiredDisplays.SelectedItem is not ComboBoxItem { Tag: DisplayInfo chosen }) return;
        await WorkAsync(async () =>
        {
            display = chosen;
            wiredDeviceId = chosen.DeviceId;
            selectedPreset = null;
            ShowDevice();
            await RenderAsync();
            JsonFiles.Write(WiredChoice, chosen.DeviceId);
        });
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
        ReadProgress.Visibility = Visibility.Visible;
        ReadProgress.IsActive = true;
        PageScroll.IsEnabled = Section.IsEnabled = Reconnect.IsEnabled = ConnectionButton.IsEnabled = SavePreset.IsEnabled = false;
        try
        {
            if (connectionCheck is { IsCompleted: false } pending)
            {
                checkCancellation?.Cancel();
                await pending;
            }
            if (connectionChanged)
            {
                connectionChanged = false;
                await RenderAsync();
            }
            await action();
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        { Notice.Text = ex.Message; }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally
        {
            working = false;
            if (!lifetime.IsCancellationRequested)
            {
                ReadProgress.IsActive = false;
                ReadProgress.Visibility = Visibility.Collapsed;
                PageScroll.IsEnabled = Section.IsEnabled = Reconnect.IsEnabled = ConnectionButton.IsEnabled = true;
                SavePreset.IsEnabled = !WaitingToReconnect && (adb.Device != null || display != null);
            }
        }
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
        ShowInstallState(); ShowDevice(); Notice.Text = "连接组件已就绪。";
    });

    private async void Connect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        StopConnectionMonitoring();
        deviceKey = null;
        selectedPreset = null;
        if (ReferenceEquals(sender, Reconnect) && lastAddress != null) Address.Text = lastAddress;
        ToolsList.Children.Clear();
        Notice.Text = "正在连接。首次连接请在显示器上允许这台电脑调试。";
        try { wirelessModel = await adb.ConnectAsync(Address.Text, Token); }
        catch
        {
            ShowDevice();
            Network.Visibility = Visibility.Visible;
            await RenderAsync();
            throw;
        }
        lastAddress = adb.Device!;
        JsonFiles.Write(MonitorAdb.AddressFile, lastAddress);
        CompanionStatus.Text = "尚未检测";
        StartConnectionMonitoring();
        ShowDevice();
        Network.Visibility = Visibility.Collapsed;
        await RenderAsync();
    });

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        StopConnectionMonitoring();
        adb.Dispose();
        wirelessModel = null;
        ShowDevice();
        deviceKey = null;
        selectedPreset = null;
        DisconnectButton.Visibility = Visibility.Collapsed;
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

    private async void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PageScroll == null) return;
        PageScroll.ChangeView(null, 0, null, true);
        await WorkAsync(RenderAsync);
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        if (adb.Device == null) LoadWiredDisplays();
        adb.InvalidateCapabilities();
        await RenderAsync();
    });

    private void ControlRow(string title, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 16, RowSpacing = 3 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = Label(title);
        row.Children.Add(label);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        row.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 425;
            Grid.SetColumn(control, stacked ? 0 : 1);
            Grid.SetRow(control, stacked ? 1 : 0);
            Grid.SetColumnSpan(control, stacked ? 2 : 1);
        };
        ToolsList.Children.Add(new Border { Child = row, Padding = new Thickness(0, 6, 0, 7),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                global::Windows.UI.Color.FromArgb(255, 228, 219, 198)) });
    }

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

    private void Range(string title, int min, int max, int current, Func<int, Task> apply, int step = 1)
    {
        var valueLabel = Label(current.ToString());
        valueLabel.HorizontalAlignment = HorizontalAlignment.Right;
        var slider = new Slider { Minimum = min, Maximum = max, Value = current, StepFrequency = step,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, e) => valueLabel.Text = $"{e.NewValue:0}";
        int committed = current;
        async Task CommitAsync()
        {
            int target = (int)Math.Round(slider.Value);
            if (working || target == committed || !slider.IsLoaded) return;
            await WorkAsync(async () =>
            {
                try { await apply(target); committed = target; Record($"{title} · {target}"); }
                catch { if (!Token.IsCancellationRequested) await RenderAsync(); throw; }
            });
        }
        // A Slider handles pointer release on its thumb before the routed event reaches us.
        slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
            DispatcherQueue.TryEnqueue(async () => await CommitAsync())), true);
        slider.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(async (_, e) =>
        {
            if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
                or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown)
                await CommitAsync();
        }), true);
        var editor = new Grid { ColumnSpacing = 9 };
        editor.ColumnDefinitions.Add(new ColumnDefinition());
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        editor.Children.Add(slider);
        Grid.SetColumn(valueLabel, 1);
        editor.Children.Add(valueLabel);
        ControlRow(title, editor);
    }

    private async Task RenderAsync()
    {
        ToolsList.Children.Clear();
        SectionTitle.Text = Section.SelectedItem as string ?? "画质";
        Notice.Text = "正在读取…";
        if (WaitingToReconnect)
        {
            Notice.Text = "正在重连上次的显示器。若屏上已关闭 ADB 调试，请重新开启。";
            return;
        }
        if (Section.SelectedIndex == 6)
        {
            await RenderPresetsAsync();
            return;
        }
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
                            if (read.Current != target) await RenderAsync();
                            Notice.Text = $"{name} · 显示器回读 {read.Current}";
                        });
                    }
                    Notice.Text = ToolsList.Children.Count > 0 ? "通过显示线调节当前目标屏。" :
                        "当前连接未返回 DDC/CI 亮度或对比度。连接无线调试后可读取显示器设置。";
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { Notice.Text = ex.Message; }
            }
            else Notice.Text = "连接显示器后即可使用这一页。";
            return;
        }

        Notice.Text = $"已连接 · {wirelessModel}";
        int page = Section.SelectedIndex;
        if (page is 0 or 1)
        {
            var fields = page == 0 ? PictureSettings.Picture : PictureSettings.Game;
            Dictionary<string,int> values;
            try { values = await PictureSettings.ReadAsync(adb, fields, Token); }
            catch (IOException ex) { values = []; Notice.Text = ex.Message; }
            if (page == 0)
            {
                void Group(string title, params string[] keys)
                {
                    var controls = keys.Where(values.ContainsKey).ToArray();
                    if (controls.Length == 0) return;
                    Heading(title);
                    foreach (var key in controls) Setting(PictureSettings.Picture.Single(f => f.Key == key), values[key]);
                }
                Group("画面与亮度", "picture_mode", "picture_backlight", "tv_picture_light_sensor", "tv_picture_video_local_dimming");
                Group("色彩", "picture_color_temperature", "picture_saturation", "picture_hue");
                if (values.TryGetValue("picture_color_temperature", out var temperature) && temperature == 3)
                {
                    var gains = await PictureSettings.ReadAsync(adb, PictureSettings.ColorGain, Token);
                    foreach (var field in PictureSettings.ColorGain)
                        if (gains.TryGetValue(field.Key, out var gain)) Setting(field, gain);
                }
                Group("细节与运动", "picture_contrast", "picture_brightness", "picture_sharpness", "tv_picture_advance_video_mjc_effect");
                await CompanionSectionAsync(false);
            }
            else
            {
                var watched = await adb.ObservedSettingsAsync(Token);
                foreach (var field in fields)
                {
                    if (values.TryGetValue(field.Key, out int current)) Setting(field, current);
                    else if (field.AllowFirstSelection && watched.Contains(field.Key)) Setting(field, null);
                }
                ToolsList.Children.Add(Label("320 Hz 和 FreeSync 暂无已确认的直调接口。"));
            }
        }
        else if (page == 2) await CompanionSectionAsync(true);
        else if (page == 3) await SourcesAsync();
        else if (page == 4) Remote();
        else if (page == 5) await DeviceToolsAsync();
    }

    private async Task CompanionSectionAsync(bool lighting)
    {
        Dictionary<string,int> capabilities;
        try { capabilities = await MonitorCompanion.ReadAsync(adb, Token); }
        catch (FileNotFoundException)
        {
            ToolsList.Children.Add(ActionButton("安装显示器直调组件", InstallAndCheckCompanionAsync));
            return;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ToolsList.Children.Add(Label(ex.Message));
            return;
        }

        if (!lighting)
        {
            var status = new List<string>();
            if (capabilities.TryGetValue("response", out int response)) status.Add($"响应时间 · 档位 {response}");
            if (capabilities.TryGetValue("hdr", out int hdr)) status.Add($"HDR 色调映射 · 档位 {hdr}");
            if (capabilities.TryGetValue("gamut", out int gamut)) status.Add($"色域 · {new[] {"自动","原生","sRGB","Adobe RGB","BT.2020","DCI-P3","BT.709"}.ElementAtOrDefault(gamut) ?? gamut.ToString()}");
            if (status.Count > 0)
            {
                Heading("固件读数");
                ToolsList.Children.Add(Label(string.Join("　", status)));
            }
            return;
        }

        var fields = new[] { MonitorCompanion.Mode, MonitorCompanion.Brightness, MonitorCompanion.Temperature, MonitorCompanion.Color };
        var settings = await PictureSettings.ReadAsync(adb, fields, Token);
        if (!settings.TryGetValue(MonitorCompanion.Mode.Key, out int mode) || !MonitorCompanion.Mode.Accepts(mode))
        { Notice.Text = "当前固件没有返回屏幕灯模式。"; return; }
        bool writable = capabilities.GetValueOrDefault("pm2Light") == 1;
        foreach (var field in fields)
        {
            if (!settings.TryGetValue(field.Key, out int value) || !field.Accepts(value)) continue;
            if (field == MonitorCompanion.Temperature && mode != 0 || field == MonitorCompanion.Color && mode != 2 ||
                field == MonitorCompanion.Brightness && mode is not (0 or 2)) continue;
            if (writable)
                Setting(field, value, async v =>
                {
                    var actual = await MonitorCompanion.SetLampAsync(adb, field, v, Token);
                    await RenderAsync();
                    Notice.Text = $"已提交灯光设置 · {field.Label} {ChoiceLabel(field, actual)}";
                });
            else ToolsList.Children.Add(Label($"{field.Label}　{ChoiceLabel(field, value)}"));
        }
        if (!writable) Notice.Text = "已读到屏幕灯设置。当前固件未向控制组件提供灯光控制连接。";
    }

    private static string ChoiceLabel(PictureControl field, int value) =>
        field.Choices?.FirstOrDefault(c => c.Value == value).Label ?? value.ToString();

    private void Setting(PictureControl field, int? current, Func<int, Task>? write = null)
    {
        async Task Apply(int value)
        {
            if (write != null) { await write(value); return; }
            var read = await PictureSettings.WriteAsync(adb, field, value, Token);
            if (read != value || field.Key is Mode or Temperature or "tv_picture_light_sensor") await RenderAsync();
            Notice.Text = read == value ? $"{field.Label} · 设置回读 {ChoiceLabel(field, read)}" :
                $"显示器没有接受所选值。{field.Label}仍为 {ChoiceLabel(field, read)}。";
        }
        if (field.Choices == null)
        {
            if (current is int value && field.Accepts(value)) Range(field.Label, field.Min, field.Max, value, Apply,
                PictureSettings.ColorGain.Contains(field) ? 10 : 1);
            return;
        }
        var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in field.Choices) choice.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        choice.SelectedItem = choice.Items.Cast<ComboBoxItem>().SingleOrDefault(x => (int)x.Tag == current);
        if (choice.SelectedItem == null && current.HasValue)
        {
            var firmware = new ComboBoxItem { Content = $"当前固件档位 · {current}", Tag = current.Value, IsEnabled = false };
            choice.Items.Add(firmware);
            choice.SelectedItem = firmware;
        }
        choice.PlaceholderText = "尚未设置";
        choice.SelectionChanged += async (_, _) =>
        {
            if (choice.SelectedItem is ComboBoxItem item)
                await WorkAsync(async () => { try { await Apply((int)item.Tag); } catch { await RenderAsync(); throw; } });
        };
        AutomationProperties.SetName(choice, field.Label);
        ControlRow(field.Label, choice);
    }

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

    private async Task KeyAsync(string key)
    {
        await adb.ShellAsync(["input", "keyevent", "KEYCODE_" + key], Token);
        Notice.Text = "已发送遥控按键。";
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
        StopConnectionMonitoring();
        lifetime.Cancel();
        openDialog?.Hide();
        adb.Dispose();
    }
}
