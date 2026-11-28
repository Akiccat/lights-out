using Microsoft.UI.Xaml.Input;
using Windows.System;
using LightsOut.App.MonitorTools;
using LightsOut.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace LightsOut.App;

internal enum MonitorSection { Connection, Picture, Light, Games, Sources, Remote, Maintenance, Presets }

public sealed partial class MonitorPanel : UserControl, IDisposable
{
    private readonly MonitorAdb adb = new();
    private readonly CancellationTokenSource lifetime = new();
    private string? wirelessModel;
    private string? recentAddress;
    private NetworkDisplay[] foundDevices = [];
    private bool scanning;
    private bool Connected => adb.Device != null;
    private ContentDialog? openDialog;
    private readonly Microsoft.UI.WindowId owner;
    private readonly Queue<string> history = new();
    private TaskCompletionSource? activeWork;
    private bool working => activeWork != null;
    private CancellationToken Token { get; }
    private bool disposed;
    private Task? disconnecting;

    internal static readonly (MonitorSection Section, string Title)[] Sections =
    [
        (MonitorSection.Connection, "连接与组件"), (MonitorSection.Picture, "显示参数"), (MonitorSection.Light, "屏幕灯"),
        (MonitorSection.Games, "游戏辅助"),
        (MonitorSection.Sources, "输入与声音"), (MonitorSection.Remote, "遥控器"), (MonitorSection.Maintenance, "设备维护"),
        (MonitorSection.Presets, "我的预设")
    ];
    internal MonitorSection CurrentSection { get; private set; } = MonitorSection.Connection;
    private readonly Action<MonitorSection> selectSection;
    private readonly Action<bool> enableNavigation;
    private readonly Action<bool> updateMenus;
    private bool ready;
    private StackPanel? sectionHost;

    internal MonitorPanel(Microsoft.UI.WindowId owner, Action<MonitorSection> selectSection, Action<bool> enableNavigation, Action<bool> updateMenus)
    {
        Token = lifetime.Token;
        this.owner = owner;
        this.selectSection = selectSection;
        this.enableNavigation = enableNavigation;
        this.updateMenus = updateMenus;
        InitializeComponent();
        InitializeConnectionMonitoring();
        if (File.Exists(MonitorAdb.AddressFile))
        {
            try
            {
                recentAddress = JsonFiles.Read<string>(MonitorAdb.AddressFile);
                Address.Text = recentAddress;
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        Address.TextChanged += (_, _) => UpdateConnectionForm();
        ShowDevice();
        PageScroll.SizeChanged += (_, _) => ArrangeSectionCards();
        Loaded += FirstLoad;
    }

    private async void FirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= FirstLoad;
        ready = true;
        await WorkAsync(RenderAsync);
    }

    private void ShowDevice()
    {
        if (!Connected && CurrentSection != MonitorSection.Connection)
        {
            CurrentSection = MonitorSection.Connection;
            PageScroll.ChangeView(null, 0, null, true);
        }
        updateMenus(Connected);
        SavePreset.Visibility = Connected ? Visibility.Visible : Visibility.Collapsed;
        DeviceTitle.Text = Connected ? wirelessModel ?? "显示器" : "未连接显示器";
        DeviceDetail.Text = Connected ? $"已连接 · {adb.Device}" : "";
        DeviceDetail.Visibility = Connected || WaitingToReconnect ? Visibility.Visible : Visibility.Collapsed;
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
        bool idle = !Connected && !waiting;
        bool needsAdb = !MonitorAdb.Installed && !Connected;

        Installer.Visibility = needsAdb ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryPanel.Visibility = idle && !needsAdb ? Visibility.Visible : Visibility.Collapsed;
        ConnectedSummary.Visibility = Connected ? Visibility.Visible : Visibility.Collapsed;
        WaitingPanel.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        KeepConnectionRow.Visibility = needsAdb ? Visibility.Collapsed : Visibility.Visible;

        if (Connected) ConnectedLine.Text = $"{wirelessModel ?? "显示器"}\n{adb.Device}";
        if (waiting)
            WaitingText.Text = $"正在等待 {monitoredAddress} 恢复 ADB。保持电视供电和网络，恢复后会自动重新连接。";
        if (!idle) return;

        RecentPanel.Visibility = recentAddress is { Length: > 0 } && !scanning ? Visibility.Visible : Visibility.Collapsed;
        RecentAddress.Text = recentAddress ?? "";
        DiscoverAction.IsEnabled = !scanning;
        DiscoverLabel.Text = scanning ? "正在查找…" : foundDevices.Length > 0 ? "重新查找" : "查找显示器";
        ManualConnect.IsEnabled = !string.IsNullOrWhiteSpace(Address.Text);
    }

    private async void Discover_Click(object sender, RoutedEventArgs e)
    {
        scanning = true;
        UpdateConnectionForm();
        try
        {
            await WorkAsync(async () =>
            {
                Notice.Text = "正在查找同一网络中的显示器…";
                var found = await MonitorDiscovery.FindAsync(MonitorAdb.Installed ? adb : null, Token);
                ShowFound(found);
                Notice.Text = found.Length == 0
                    ? "没有找到显示器。确认电视与电脑连在同一网络、电视已开启无线调试，然后重试。"
                    : $"找到 {found.Length} 台显示器，选择要连接的一台。";
            });
        }
        finally
        {
            scanning = false;
            UpdateConnectionForm();
        }
    }

    private void ShowFound(NetworkDisplay[] found)
    {
        foundDevices = found;
        FoundList.Children.Clear();
        FoundPanel.Visibility = found.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = found.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (found.Length == 0) return;
        FoundCaption.Text = found.Length == 1 ? "找到 1 台设备" : $"找到 {found.Length} 台设备";
        foreach (var device in found)
        {
            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = device.Name, FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = device.Endpoint, FontSize = 11,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 89, 84, 69)) });
            var connect = new Button { Content = "连接", MinWidth = 76, VerticalAlignment = VerticalAlignment.Center };
            connect.Click += async (_, _) => await WorkAsync(() => ConnectAsync(device.Endpoint));
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(text);
            Grid.SetColumn(connect, 1);
            grid.Children.Add(connect);
            FoundList.Children.Add(new Border
            {
                Child = grid, Padding = new Thickness(12, 8, 10, 8), CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 255, 252, 241)),
                BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 228, 219, 198))
            });
        }
    }

    private void ResetFound()
    {
        foundDevices = [];
        FoundList.Children.Clear();
        FoundPanel.Visibility = Visibility.Collapsed;
        EmptyHint.Visibility = Visibility.Collapsed;
    }

    private void ManualToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = ManualPanel.Visibility != Visibility.Visible;
        ManualPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ManualToggle.Content = open ? "收起手动输入" : "找不到？手动输入地址";
        if (open) Address.Focus(FocusState.Programmatic);
    }

    private void PairToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = PairPanel.Visibility != Visibility.Visible;
        PairPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PairToggle.Content = open ? "收起无线调试配对" : "无线调试配对";
    }

    private async void Recent_Click(object sender, RoutedEventArgs e) => await WorkAsync(() => ConnectAsync(recentAddress ?? ""));

    private async void ManualConnect_Click(object sender, RoutedEventArgs e) => await WorkAsync(() => ConnectAsync(Address.Text));

    private async void Install_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        Notice.Text = "正在下载并校验 Google 连接组件…";
        await MonitorAdb.InstallAsync(Token);
        UpdateConnectionForm(); Notice.Text = "无线调试工具已就绪，点「查找显示器」开始。";
    });

    private async Task ConnectAsync(string endpoint)
    {
        if (Connected || WaitingToReconnect) return;
        if (string.IsNullOrWhiteSpace(endpoint)) throw new IOException("请先填写显示器地址。");
        endpoint = endpoint.Trim();
        Notice.Text = "正在连接。首次连接请在显示器上允许这台电脑调试。";
        try { wirelessModel = await adb.ConnectAsync(endpoint, Token); }
        catch { adb.Dispose(); throw; }
        Address.Text = endpoint;
        recentAddress = endpoint;
        StartConnectionMonitoring();
        ResetFound();
        ShowDevice();
        if (adb.Device is { } address) JsonFiles.Write(MonitorAdb.AddressFile, address);
        await RenderAsync();
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        deviceKey = null;
        selectedPreset = null;
        StopConnectionMonitoring();
        await DisconnectAdbAsync();
        wirelessModel = null;
        ResetFound();
        ShowDevice();
        await RenderAsync();
        Notice.Text = "已断开连接。";
    });

    private async void Pair_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        var code = PairCode.Password;
        PairCode.Password = "";
        try { await adb.PairAsync(PairAddress.Text, code, Token); }
        finally { if (!Connected) adb.Dispose(); }
        PairPanel.Visibility = Visibility.Collapsed;
        PairToggle.Content = "无线调试配对";
        ManualPanel.Visibility = Visibility.Visible;
        ManualToggle.Content = "收起手动输入";
        Address.Focus(FocusState.Programmatic);
        Notice.Text = "配对成功。把电视无线调试页面上显示的连接地址填到上面，然后点「连接」。";
    });

    private async Task WorkAsync(Func<Task> action)
    {
        if (working || lifetime.IsCancellationRequested) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activeWork = completion;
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
            Token.ThrowIfCancellationRequested();
            await action();
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        { Notice.Text = ex.Message; }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally
        {
            activeWork = null;
            completion.TrySetResult();
            if (!lifetime.IsCancellationRequested)
            {
                ReadProgress.IsActive = false;
                ReadProgress.Visibility = Visibility.Collapsed;
                enableNavigation(true);
                PageScroll.IsEnabled = true;
                SavePreset.IsEnabled = Connected;
            }
        }
    }

    internal Task ShowSectionAsync(MonitorSection section)
    {
        if (section == CurrentSection || (!Connected && section != MonitorSection.Connection)) return Task.CompletedTask;
        CurrentSection = section;
        PageScroll.ChangeView(null, 0, null, true);
        return ready ? WorkAsync(RenderAsync) : Task.CompletedTask;
    }

    // Called within an active operation (for example after saving a preset).
    private Task NavigateAsync(MonitorSection section)
    {
        CurrentSection = section;
        selectSection(section);
        PageScroll.ChangeView(null, 0, null, true);
        return RenderAsync();
    }

    private void ArrangeSectionCards()
    {
        bool connection = CurrentSection == MonitorSection.Connection;
        bool companion = connection && Connected;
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
        Add(new Border { Child = row, Padding = new Thickness(0, 6, 0, 7),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                global::Windows.UI.Color.FromArgb(255, 228, 219, 198)) });
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap };
    private void Heading(string text) => Add(new TextBlock { Text = text, FontSize = 16, Margin = new Thickness(0,5,0,0) });

    /// <summary>Adds to the open section, or to the page when no section is open.</summary>
    private void Add(FrameworkElement element) => (sectionHost ?? ToolsList).Children.Add(element);

    private StackPanel SectionContent(string title, bool expanded)
    {
        var content = new StackPanel { Spacing = 4 };
        var body = new Border
        {
            Child = content,
            BorderThickness = new Thickness(2, 0, 0, 0),
            BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 228, 219, 198)),
            Padding = new Thickness(12, 3, 0, 6),
            Margin = new Thickness(7, 0, 0, 0),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed
        };
        var chevron = new FontIcon
        {
            Glyph = expanded ? "\uE70E" : "\uE70D",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new TextBlock
        {
            Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(chevron, 1);
        headerGrid.Children.Add(chevron);
        var header = new Button
        {
            Content = headerGrid,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 245, 237, 216)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(header, title + " 分组");
        header.Click += (_, _) =>
        {
            bool open = body.Visibility == Visibility.Visible;
            body.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            chevron.Glyph = open ? "\uE70D" : "\uE70E";
        };
        var section = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 6) };
        section.Children.Add(header);
        section.Children.Add(body);
        ToolsList.Children.Add(section);
        return content;
    }

    private void InSection(string title, Action body, bool expanded = true)
    {
        var previous = sectionHost;
        sectionHost = SectionContent(title, expanded);
        try { body(); } finally { sectionHost = previous; }
    }

    private async Task InSectionAsync(string title, Func<Task> body, bool expanded = true)
    {
        var previous = sectionHost;
        sectionHost = SectionContent(title, expanded);
        try { await body(); } finally { sectionHost = previous; }
    }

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
        if (operation.Length > 1024) operation = operation[..1024] + "…";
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
        if (index > 0) Add(grid);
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
                catch { if (!Token.IsCancellationRequested) slider.Value = committed; throw; }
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
        if (Token.IsCancellationRequested) return;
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
            if (Connected) await RenderCompanionPageAsync();
            else Notice.Text = WaitingToReconnect ? "正在重连上次的显示器。" : "";
            return;
        }
        if (page == MonitorSection.Presets)
        {
            await RenderPresetsAsync();
            return;
        }
        if (!Connected) return;

        Notice.Text = $"已连接 · {wirelessModel}";
        if (page == MonitorSection.Light)
        {
            await LightAsync();
        }
        else if (page is MonitorSection.Picture or MonitorSection.Games)
        {
            var fields = page == MonitorSection.Picture ? PictureSettings.Picture : PictureSettings.Game;
            Dictionary<string,int> values;
            try { values = await PictureSettings.ReadAsync(adb, fields, Token); }
            catch (IOException ex) { values = []; Notice.Text = ex.Message; }
            if (page == MonitorSection.Picture)
            {
                void Controls(params string[] keys)
                {
                    foreach (var key in keys.Where(values.ContainsKey))
                    {
                        var field = PictureSettings.Picture.Single(f => f.Key == key);
                        // The firmware reports -1 for an item it has no value for yet; it still
                        // gets a picker so the first selection can be made from here.
                        if (field.Accepts(values[key])) Setting(field, values[key]);
                        else if (values[key] < 0) Setting(field, null);
                    }
                }

                InSection("画面与亮度", () => Controls(
                    "picture_mode", "picture_backlight", "tv_picture_light_sensor", "tv_picture_video_local_dimming",
                    "picture_contrast", "picture_brightness",
                    "tv_picture_video_adaptive_luma_control", "tv_picture_video_local_contrast_control",
                    "picture_black_stretch", "picture_gamma_mode", "picture_gamma"));

                await InSectionAsync("色彩", async () =>
                {
                    Controls("picture_color_temperature", "tv_picture_video_color_space", "tv_picture_video_auto_color",
                        "tv_picture_video_blue_stretch", "picture_saturation", "picture_hue");
                    if (values.TryGetValue("picture_color_temperature", out var temperature) &&
                        temperature == PictureSettings.CustomTemperature)
                    {
                        var gains = await PictureSettings.ReadAsync(adb, PictureSettings.ColorGain, Token);
                        foreach (var field in PictureSettings.ColorGain)
                            if (gains.TryGetValue(field.Key, out var gain)) Setting(field, gain);
                    }
                });

                await InSectionAsync("色彩管理 · 逐色", async () =>
                {
                    var tune = await PictureSettings.ReadAsync(adb,
                        [PictureSettings.ColorTune, .. PictureSettings.ColorTuneFields], Token);
                    if (tune.TryGetValue(PictureSettings.ColorTune.Key, out var enabled))
                        Setting(PictureSettings.ColorTune, enabled);
                    foreach (var field in PictureSettings.ColorTuneFields)
                        if (tune.TryGetValue(field.Key, out var level)) Setting(field, level);
                }, expanded: false);

                InSection("清晰度与细节", () => Controls(
                    "picture_sharpness", "picture_dynamic_definition", "tv_picture_video_precision_detail",
                    "tv_picture_video_noise_reduction", "tv_picture_video_aisr", "tv_picture_video_de_counter"));

                InSection("运动与响应", () =>
                {
                    Controls("tv_picture_advance_video_mjc_effect", PictureSettings.Response.Key);
                    if (values.ContainsKey("tv_picture_advance_video_mjc_effect"))
                        Add(Label("运动补偿只在电影、游戏等非标准模式生效，需关闭 FreeSync 与 320 Hz。"));
                });

                await FirmwareReadingsAsync();
                Add(ActionButton("恢复当前模式默认值", ResetPictureAsync));
            }
            else
            {
                var watched = await adb.ObservedSettingsAsync(Token);
                foreach (var field in fields)
                {
                    if (values.TryGetValue(field.Key, out int current)) Setting(field, current);
                    else if (field.AllowFirstSelection && watched.Contains(field.Key)) Setting(field, null);
                }
                Add(Label("320 Hz 和 FreeSync 暂无已确认的直调接口。"));
            }
        }
        else if (page == MonitorSection.Sources) await SourcesAsync();
        else if (page == MonitorSection.Remote) Remote();
        else if (page == MonitorSection.Maintenance) await DeviceToolsAsync();
    }

    private async Task LightAsync()
    {
        ScreenLight? light;
        try { light = await MonitorLight.ReadAsync(adb, Token); }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ToolsList.Children.Add(Label(ex.Message));
            return;
        }
        if (light is null)
        {
            ToolsList.Children.Add(Label("这台电视没有返回屏幕灯设置。"));
            return;
        }

        Heading("灯效");
        Setting(MonitorLight.Mode, light.Mode);
        if (light.Mode is 0 or 2)
        {
            Heading("亮度");
            Setting(MonitorLight.Illumination, light.Illumination + 1);
        }
        if (light.Mode == 0)
        {
            Heading("照明色温");
            Setting(MonitorLight.Temperature, light.Temperature);
        }
        if (light.Mode == 2)
        {
            Heading("纯色颜色");
            Setting(MonitorLight.ColorValue, light.Color);
        }
        ToolsList.Children.Add(Label(light.Mode switch
        {
            1 => "屏幕同色跟随画面取色，只需选择灯效模式。",
            3 => "七彩梦境按电视内置循环运行。",
            4 => "关闭后电视会向灯控下发熄灯动作。",
            _ => "亮度挡位 1 最暗，15 最亮。"
        }));
    }

    private async Task ResetPictureAsync()
    {
        await PictureSettings.ResetModeAsync(adb, Token);
        Notice.Text = "已恢复当前画面模式的默认值。";
        await Task.Delay(1500, Token);
        await RenderAsync();
    }

    private async Task FirmwareReadingsAsync()
    {
        // Tone mapping only exists inside an HDR picture mode; showing it in SDR invites
        // changing a value that has no visible effect until the panel switches on its own.
        HdrReading? reading = null;
        try { reading = await MonitorHdr.ReadAsync(adb, Token); }
        catch (Exception ex) when (ex is IOException or TimeoutException) { /* No confirmed HDR state, so no section. */ }
        if (reading is { InScene: true })
        {
            InSection("HDR", () =>
            {
                if (reading.Confirmed) Setting(PictureSettings.HdrTone, reading.Menu);
                else ControlRow("HDR 色调映射", Label("当前固件没有返回可确认的 HDR 档位。"));
            });
        }
    }

    private static string ChoiceLabel(PictureControl field, int value) =>
        field.Choices?.FirstOrDefault(c => c.Value == value).Label ?? value.ToString();

    private void Setting(PictureControl field, int? current)
    {
        async Task Apply(int value)
        {
            var read = await PictureSettings.WriteAsync(adb, field, value, Token);
            if (read != value || field.Key is Mode or Temperature or "tv_picture_light_sensor" or MonitorLight.ModeKey) await RenderAsync();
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
        var confirmed = choice.SelectedItem;
        choice.PlaceholderText = "尚未设置";
        choice.SelectionChanged += async (_, _) =>
        {
            if (choice.SelectedItem is ComboBoxItem item)
                await WorkAsync(async () =>
                {
                    try { await Apply((int)item.Tag); confirmed = item; }
                    catch { if (!Token.IsCancellationRequested) choice.SelectedItem = confirmed; throw; }
                });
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

    private async Task DisconnectAdbAsync()
    {
        if (disconnecting != null) { await disconnecting; return; }
        try
        {
            disconnecting = StopAndReleaseAdbAsync();
            await disconnecting;
        }
        finally { disconnecting = null; }
    }

    private async Task StopAndReleaseAdbAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await MonitorTool.StopResidentAsync(adb, timeout.Token); }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
            or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        finally { adb.Dispose(); }
    }

    internal async Task ShutdownAsync()
    {
        if (disposed) return;
        StopConnectionMonitoring();
        lifetime.Cancel();
        try { openDialog?.Hide(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        try
        {
            var draining = Task.WhenAll(activeWork?.Task ?? Task.CompletedTask, connectionCheck ?? Task.CompletedTask);
            try { await draining.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { /* Release the local ADB job below even if the operation is stuck. */ }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
            await DisconnectAdbAsync();
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopConnectionMonitoring();
        connectionTimer.Tick -= ConnectionTimer_Tick;
        lifetime.Cancel();
        adb.Dispose();
        lifetime.Dispose();
    }
}
