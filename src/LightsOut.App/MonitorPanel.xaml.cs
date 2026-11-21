using Microsoft.UI.Xaml.Input;
using Windows.System;
using LightsOut.App.MonitorTools;
using LightsOut.Core;
using LightsOut.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace LightsOut.App;

internal enum MonitorLink { None, Wired, Wireless }
internal enum MonitorSection { Connection, Picture, Games, Sources, Remote, Maintenance, Presets }

public sealed partial class MonitorPanel : UserControl, IDisposable
{
    private readonly MonitorAdb adb = new();
    private readonly CancellationTokenSource lifetime = new();
    private static readonly string WiredChoice = Path.Combine(ProductPaths.Root, "local", "monitor", "wired-display.json");
    private DisplayInfo? display;
    private string? wiredDeviceId;
    private string? wirelessModel;
    private MonitorLink Link => adb.Device != null ? MonitorLink.Wireless : display != null ? MonitorLink.Wired : MonitorLink.None;
    internal static bool Available(MonitorSection section, MonitorLink link) =>
        section == MonitorSection.Connection || link == MonitorLink.Wireless ||
        (link == MonitorLink.Wired && section is MonitorSection.Picture or MonitorSection.Presets);
    private ContentDialog? openDialog;
    private readonly Microsoft.UI.WindowId owner;
    private readonly Queue<string> history = new();
    private bool working;
    private CancellationToken Token => lifetime.Token;

    internal static readonly (MonitorSection Section, string Title)[] Sections =
    [
        (MonitorSection.Connection, "连接与组件"), (MonitorSection.Picture, "画质"), (MonitorSection.Games, "游戏辅助"),
        (MonitorSection.Sources, "输入与声音"), (MonitorSection.Remote, "遥控器"), (MonitorSection.Maintenance, "设备维护"),
        (MonitorSection.Presets, "我的预设")
    ];
    internal MonitorSection CurrentSection { get; private set; } = MonitorSection.Connection;
    private readonly Action<MonitorSection> selectSection;
    private readonly Action<bool> enableNavigation;
    private readonly Action<MonitorLink> updateMenus;
    private bool ready;

    internal MonitorPanel(Microsoft.UI.WindowId owner, Action<MonitorSection> selectSection, Action<bool> enableNavigation, Action<MonitorLink> updateMenus)
    {
        this.owner = owner;
        this.selectSection = selectSection;
        this.enableNavigation = enableNavigation;
        this.updateMenus = updateMenus;
        InitializeComponent();
        InitializeConnectionMonitoring();
        if (File.Exists(MonitorAdb.AddressFile))
        {
            try { Address.Text = JsonFiles.Read<string>(MonitorAdb.AddressFile); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        if (File.Exists(WiredChoice))
        {
            try { wiredDeviceId = JsonFiles.Read<string>(WiredChoice); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        Transport.SelectedItem = string.IsNullOrWhiteSpace(Address.Text) && wiredDeviceId != null ? WiredTab : WirelessTab;
        Transport.SelectionChanged += (_, _) => { Notice.Text = ""; UpdateConnectionForm(); };
        Address.TextChanged += (_, _) => UpdateConnectionForm();
        WiredDisplays.SelectionChanged += (_, _) => UpdateConnectionForm();
        UpdateConnectionForm();
        PageScroll.SizeChanged += (_, _) => ArrangeSectionCards();
        Loaded += FirstLoad;
    }

    private async void FirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= FirstLoad;
        ready = true;
        await WorkAsync(() => RenderSelectedPageAsync(refreshDisplays: true));
    }

    private void LoadWiredDisplays()
    {
        var devices = DesktopCatalog.Displays();
        var preferred = (WiredDisplays.SelectedItem as ComboBoxItem)?.Tag as DisplayInfo;
        if (display is { } connected)
        {
            display = devices.FirstOrDefault(d => d.DeviceId == connected.DeviceId);
            if (display == null) connectionTimer.Stop();
        }
        var candidate = devices.FirstOrDefault(d => d.DeviceId == (display?.DeviceId ?? preferred?.DeviceId ?? wiredDeviceId))
            ?? devices.FirstOrDefault(d => d.IsPrimary) ?? devices.FirstOrDefault();
        var items = devices.Select(d => new ComboBoxItem { Tag = d,
            Content = $"{d.FriendlyName} · {d.Bounds.Width} × {d.Bounds.Height} · {d.DeviceName.Split(Path.DirectorySeparatorChar).Last()}" }).ToArray();
        WiredDisplays.ItemsSource = items;
        WiredDisplays.SelectedItem = items.FirstOrDefault(i => ((DisplayInfo)i.Tag).DeviceId == candidate?.DeviceId);
        ShowDevice();
    }

    private void ShowDevice()
    {
        var link = Link;
        if (!Available(CurrentSection, link))
        {
            CurrentSection = MonitorSection.Connection;
            PageScroll.ChangeView(null, 0, null, true);
        }
        updateMenus(link);
        SavePreset.Visibility = link == MonitorLink.None ? Visibility.Collapsed : Visibility.Visible;
        DeviceTitle.Text = adb.Device != null ? wirelessModel ?? "无线显示器" : display?.FriendlyName ?? "未连接显示器";
        DeviceDetail.Text = adb.Device != null ? $"无线调试已连接 · {adb.Device}" :
            display != null ? $"有线控制已连接 · {display.Bounds.Width} × {display.Bounds.Height}" : "";
        DeviceDetail.Visibility = link != MonitorLink.None || WaitingToReconnect ? Visibility.Visible : Visibility.Collapsed;
        if (WaitingToReconnect)
        {
            DeviceTitle.Text = "无线连接已中断";
            DeviceDetail.Text = $"正在等待 {monitoredAddress} 恢复 ADB";
        }
        UpdateConnectionForm();
    }

    private void UpdateConnectionForm()
    {
        bool waiting = WaitingToReconnect;
        bool idle = Link == MonitorLink.None && !waiting;
        bool wireless = idle ? Transport.SelectedItem == WirelessTab : Link == MonitorLink.Wireless || waiting;
        bool needsAdb = idle && wireless && !MonitorAdb.Installed;
        Transport.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        Address.Visibility = idle && wireless ? Visibility.Visible : Visibility.Collapsed;
        WiredDisplays.Visibility = idle && !wireless ? Visibility.Visible : Visibility.Collapsed;
        Installer.Visibility = needsAdb ? Visibility.Visible : Visibility.Collapsed;
        WirelessOptions.Visibility = wireless && !needsAdb ? Visibility.Visible : Visibility.Collapsed;
        WirelessSetup.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        ConnectionAction.Visibility = needsAdb ? Visibility.Collapsed : Visibility.Visible;
        ConnectionAction.IsEnabled = !idle || (wireless ? !string.IsNullOrWhiteSpace(Address.Text) : WiredDisplays.SelectedItem != null);
        ConnectionAction.Content = waiting ? "取消自动重连" : !idle ? "断开连接" : wireless ? "连接无线设备" : "连接有线屏幕";
    }

    private void WiredDisplays_Opened(object sender, object e)
    {
        try { LoadWiredDisplays(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private async Task ConnectWiredAsync()
    {
        if (WiredDisplays.SelectedItem is not ComboBoxItem { Tag: DisplayInfo chosen })
            throw new IOException("请先选择目标显示器。");
        var values = await Task.Run(() => MonitorPicture.Read(chosen), Token);
        Token.ThrowIfCancellationRequested();
        if (values.Brightness == null && values.Contrast == null)
            throw new IOException("显示器未返回可调的亮度或对比度，请检查 DDC/CI 开关。");
        JsonFiles.Write(WiredChoice, chosen.DeviceId);
        wiredDeviceId = chosen.DeviceId;
        display = chosen;
    }

    private async Task WorkAsync(Func<Task> action)
    {
        if (working || lifetime.IsCancellationRequested) return;
        working = true;
        ReadProgress.Visibility = Visibility.Visible;
        ReadProgress.IsActive = true;
        enableNavigation(false);
        PageScroll.IsEnabled = SavePreset.IsEnabled = false;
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
                enableNavigation(true);
                PageScroll.IsEnabled = true;
                SavePreset.IsEnabled = Link != MonitorLink.None;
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
        Notice.Text = discovered.Length == 0 ? "没有收到设备广播，可以手动输入显示器 IP。" : "选中显示器后点「连接无线设备」。";
    });

    private void Found_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Found.SelectedItem is NetworkDisplay device) Address.Text = device.Address.ToString();
    }

    private async void Install_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        Notice.Text = "正在下载并校验 Google 连接组件…";
        await MonitorAdb.InstallAsync(Token);
        UpdateConnectionForm(); Notice.Text = "无线调试工具已就绪。";
    });

    private async void ConnectionAction_Click(object sender, RoutedEventArgs e)
    {
        bool disconnect = Link != MonitorLink.None || WaitingToReconnect;
        await WorkAsync(async () =>
        {
            deviceKey = null;
            selectedPreset = null;
            if (disconnect)
            {
                StopConnectionMonitoring();
                adb.Dispose();
                wirelessModel = null;
                display = null;
            }
            else
            {
                if (Link != MonitorLink.None || WaitingToReconnect) return;
                if (Transport.SelectedItem == WirelessTab)
                {
                    Notice.Text = "正在连接。首次连接请在显示器上允许这台电脑调试。";
                    try { wirelessModel = await adb.ConnectAsync(Address.Text.Trim(), Token); }
                    catch { adb.Dispose(); throw; }
                }
                else await ConnectWiredAsync();
                StartConnectionMonitoring();
            }
            ShowDevice();
            if (!disconnect && adb.Device is { } address) JsonFiles.Write(MonitorAdb.AddressFile, address);
            await RenderAsync();
            if (disconnect) Notice.Text = "已断开连接。";
        });
    }

    private async void Pair_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        var code = PairCode.Password;
        PairCode.Password = "";
        await adb.PairAsync(PairAddress.Text, code, Token);
        Notice.Text = "配对成功。请在「显示器地址」输入无线调试主页上的连接地址，再点「连接无线设备」。";
    });

    internal Task ShowSectionAsync(MonitorSection section)
    {
        if (!Available(section, Link) || section == CurrentSection) return Task.CompletedTask;
        CurrentSection = section;
        PageScroll.ChangeView(null, 0, null, true);
        return ready ? WorkAsync(() => RenderSelectedPageAsync(section == MonitorSection.Connection)) : Task.CompletedTask;
    }

    // Called within an active operation (for example after saving a preset).
    private Task NavigateAsync(MonitorSection section)
    {
        CurrentSection = section;
        selectSection(section);
        PageScroll.ChangeView(null, 0, null, true);
        return RenderAsync();
    }

    private async Task RenderSelectedPageAsync(bool refreshDisplays)
    {
        if (refreshDisplays) LoadWiredDisplays();
        await RenderAsync();
    }

    private void ArrangeSectionCards()
    {
        bool connection = CurrentSection == MonitorSection.Connection;
        bool companion = connection && Link == MonitorLink.Wireless;
        SectionCard.Visibility = !connection || companion ? Visibility.Visible : Visibility.Collapsed;
        bool sideBySide = companion && PageScroll.ActualWidth >= 760;
        ComponentColumn.Width = sideBySide ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
        SectionCards.ColumnSpacing = sideBySide ? 12 : 0;
        SectionCards.RowSpacing = companion && !sideBySide ? 12 : 0;
        Grid.SetColumn(SectionCard, sideBySide ? 1 : 0);
        Grid.SetRow(SectionCard, companion && !sideBySide ? 1 : 0);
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
        var page = CurrentSection;
        bool connection = page == MonitorSection.Connection;
        Network.Visibility = connection ? Visibility.Visible : Visibility.Collapsed;
        SectionTitle.Text = connection ? "电视端组件" : Sections.First(item => item.Section == page).Title;
        Notice.Text = "正在读取…";
        RefreshPage.Content = connection ? "检测组件" : "刷新";
        ArrangeSectionCards();
        if (connection)
        {
            if (Link == MonitorLink.Wireless) await RenderCompanionPageAsync();
            else Notice.Text = WaitingToReconnect ? "正在重连上次的显示器。" : "";
            return;
        }
        if (page == MonitorSection.Presets)
        {
            await RenderPresetsAsync();
            return;
        }
        if (adb.Device == null)
        {
            if (page == MonitorSection.Picture && display != null)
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
        if (page is MonitorSection.Picture or MonitorSection.Games)
        {
            var fields = page == MonitorSection.Picture ? PictureSettings.Picture : PictureSettings.Game;
            Dictionary<string,int> values;
            try { values = await PictureSettings.ReadAsync(adb, fields, Token); }
            catch (IOException ex) { values = []; Notice.Text = ex.Message; }
            if (page == MonitorSection.Picture)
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
                if (values.TryGetValue("picture_color_temperature", out var temperature) && temperature == PictureSettings.CustomTemperature)
                {
                    var gains = await PictureSettings.ReadAsync(adb, PictureSettings.ColorGain, Token);
                    foreach (var field in PictureSettings.ColorGain)
                        if (gains.TryGetValue(field.Key, out var gain)) Setting(field, gain);
                }
                Group("细节与运动", "picture_contrast", "picture_brightness", "picture_sharpness", "tv_picture_advance_video_mjc_effect");
                await FirmwareReadingsAsync();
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
        else if (page == MonitorSection.Sources) await SourcesAsync();
        else if (page == MonitorSection.Remote) Remote();
        else if (page == MonitorSection.Maintenance) await DeviceToolsAsync();
    }

    private async Task FirmwareReadingsAsync()
    {
        Dictionary<string,int> capabilities;
        try { capabilities = await MonitorCompanion.ReadAsync(adb, Token); }
        catch (FileNotFoundException)
        {
            ControlRow("HDR 色调映射", Label("安装电视端组件后可检测当前输入支持的选项。"));
            ToolsList.Children.Add(ActionButton("管理电视端组件", () => NavigateAsync(MonitorSection.Connection)));
            return;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ToolsList.Children.Add(Label(ex.Message));
            return;
        }

        Heading("HDR");
        if (capabilities.GetValueOrDefault("picture") != 1)
        {
            ToolsList.Children.Add(Label("将电视端组件更新至 1.2 可读取并调节 HDR 色调映射。"));
            ToolsList.Children.Add(ActionButton("管理电视端组件", () => NavigateAsync(MonitorSection.Connection)));
        }
        else if (capabilities.TryGetValue("hdr", out var mapping))
        {
            var control = PictureSettings.HdrTone;
            if (MonitorCompanion.CanChooseHdr(capabilities, mapping))
                Setting(control with { Choices = control.Choices!.Where(c => MonitorCompanion.CanChooseHdr(capabilities, c.Value)).ToArray() }, mapping);
            else ControlRow(control.Label, Label(mapping switch { 6 => "ST 2084", 7 => "HLG", _ => ChoiceLabel(control, mapping) }));

            if (capabilities.GetValueOrDefault("hdrPreference") == 1)
                ToolsList.Children.Add(Label("这里保存电视的 HDR 档位。即时画面效果和 HGiG 可在电视画质设置中确认。"));
            await AddDeviceMenuAsync("com.xiaomi.mitv.settings", "com.xiaomi.mitv.settings.DISPLAYSOUND_SETTINGS", "电视画质设置");
        }
        else ControlRow("HDR 色调映射", Label(capabilities.TryGetValue("hdrActive", out var active) && active == 0
            ? "当前画面模式未启用 HDR 映射" : "当前固件未返回可用的映射档位"));
        var status = new List<string>();
        if (capabilities.TryGetValue("response", out int response)) status.Add($"响应时间 · 档位 {response}");
        if (capabilities.TryGetValue("gamut", out int gamut)) status.Add($"色域 · {new[] {"自动","原生","sRGB","Adobe RGB","BT.2020","DCI-P3","BT.709"}.ElementAtOrDefault(gamut) ?? gamut.ToString()}");
        if (status.Count > 0)
        {
            Heading("固件读数");
            ToolsList.Children.Add(Label(string.Join("　", status)));
        }
    }

    private static string ChoiceLabel(PictureControl field, int value) =>
        field.Choices?.FirstOrDefault(c => c.Value == value).Label ?? value.ToString();

    private void Setting(PictureControl field, int? current)
    {
        async Task Apply(int value)
        {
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
