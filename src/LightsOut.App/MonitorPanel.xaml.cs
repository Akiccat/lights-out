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
    private readonly global::Windows.UI.ViewManagement.UISettings systemUi = new();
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
    // 电视遥控器改画面模式时我们这边收不到通知，靠这个轻量轮询把下拉对齐；只读 picture_mode。
    // 5 秒一次，且只在「画面」页开着时跑——离开这一页定时器会被停掉，不留空转。
    private readonly DispatcherTimer modeSync = new() { Interval = TimeSpan.FromSeconds(5) };
    private ComboBox? pictureModeBox;
    private int? pictureModeShown;
    private bool? hdrShown;
    private Task<bool>? modeCheck;
    private CancellationTokenSource? modeCancellation;
    private bool panelVisible, pagePending;
    private CancellationTokenSource? pageRead;
    private TaskCompletionSource? renderWait;
    private Func<Task>? queuedBody;

    internal MonitorPanel(Microsoft.UI.WindowId owner, Action<MonitorSection> selectSection, Action<bool> enableNavigation, Action<bool> updateMenus)
    {
        Token = lifetime.Token;
        this.owner = owner;
        this.selectSection = selectSection;
        this.enableNavigation = enableNavigation;
        this.updateMenus = updateMenus;
        InitializeComponent();
        InitializeConnectionMonitoring();
        modeSync.Tick += ModeSync_Tick;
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
        ConfigurePageLayout();
        Loaded += FirstLoad;
    }

    private async void FirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= FirstLoad;
        ready = true;
        SyncModePoll();
        await RequestPageAsync();
    }

    private void ShowDevice()
    {
        if (!Connected && CurrentSection != MonitorSection.Connection)
        {
            CurrentSection = MonitorSection.Connection;
            PageScroll.ChangeView(null, 0, null, true);
        }
        updateMenus(Connected);
        SyncModePoll();
        SavePreset.Visibility = Connected ? Visibility.Visible : Visibility.Collapsed;
        DeviceTitle.Text = Connected ? wirelessModel ?? "显示器" : "未连接显示器";
        DeviceDetail.Text = Connected ? $"已连接 · {adb.Device}" : "";
        DeviceLine.Visibility = Connected || WaitingToReconnect ? Visibility.Visible : Visibility.Collapsed;
        LinkLight.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[Connected ? "ConnectionBrush" : "AmberBrush"];
        if (WaitingToReconnect)
        {
            DeviceTitle.Text = "无线连接已中断";
            DeviceDetail.Text = monitoredAddress ?? "";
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

        if (waiting) WaitingText.Text = "正在尝试重新连接。请让显示器保持通电并连接网络。";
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
            var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = device.Name, FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = device.Endpoint,
                Style = (Style)Application.Current.Resources["TelemetryTextStyle"] });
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
                Child = grid, Style = (Style)PageRoot.Resources["DeviceRowStyle"]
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
        ManualToggle.Content = open ? "收起手动输入" : "手动输入地址";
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
        Notice.Text = "正在启用连接组件…";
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
        if (adb.Device is { } address) MonitorIdentity.Save(new MonitorIdentity(adb.Serial ?? "", address, wirelessModel ?? ""));
        await RequestPageAsync();
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        deviceKey = null;
        selectedPreset = null;
        freeSyncMemory = null;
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

    private async Task WorkAsync(Func<Task> action, bool pageOnly = false)
    {
        if (working || lifetime.IsCancellationRequested) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activeWork = completion;
        ReadProgress.Visibility = pageOnly ? Visibility.Collapsed : Visibility.Visible;
        ReadProgress.IsActive = !pageOnly;
        if (!pageOnly) enableNavigation(false);
        PageInputs.IsEnabled = SavePreset.IsEnabled = false;
        try
        {
            if (modeCheck is { IsCompleted: false } poll)
            {
                if (modeCancellation != null) await modeCancellation.CancelAsync();
                await poll;
            }
            if (connectionCheck is { IsCompleted: false } pending)
            {
                if (checkCancellation != null) await checkCancellation.CancelAsync();
                await pending;
            }
            if (connectionChanged)
            {
                connectionChanged = false;
                if (!pageOnly) await RenderAsync();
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
                if (!pagePending) ClearPlaceholders();
                if (!pageOnly) enableNavigation(true);
                PageInputs.IsEnabled = true;
                SavePreset.IsEnabled = Connected;
                // A successful connection can request its first page while the command is still finishing.
                if (!pageOnly && pagePending) await WorkAsync(LoadPendingPagesAsync, pageOnly: true);
            }
        }
    }

    internal Task ShowSectionAsync(MonitorSection section)
    {
        if (disposed || Token.IsCancellationRequested || (!Connected && section != MonitorSection.Connection))
            return Task.CompletedTask;
        if (panelVisible && section == CurrentSection) return Task.CompletedTask;
        panelVisible = true;
        CurrentSection = section;
        SyncModePoll();
        PageScroll.ChangeView(null, 0, null, true);
        return RequestPageAsync();
    }

    internal void HideSection()
    {
        panelVisible = pagePending = false;
        ClearPlaceholders();
        SyncModePoll();
        if (pageRead != null) _ = pageRead.CancelAsync();
        if (modeCancellation != null) _ = modeCancellation.CancelAsync();
    }

    // Switch the visible section immediately. ADB is shared with writes and
    // connection checks, so the previous read must unwind before the next one starts.
    private Task RequestPageAsync()
    {
        if (!ready || !panelVisible || Token.IsCancellationRequested) return Task.CompletedTask;
        PreparePage();
        pagePending = true;
        if (pageRead != null) _ = pageRead.CancelAsync();
        return working ? Task.CompletedTask : WorkAsync(LoadPendingPagesAsync, pageOnly: true);
    }

    private async Task LoadPendingPagesAsync()
    {
        while (pagePending && !Token.IsCancellationRequested)
        {
            pagePending = false;
            using var read = CancellationTokenSource.CreateLinkedTokenSource(Token);
            pageRead = read;
            try
            {
                // Let WinUI paint the selection before starting I/O. Rapid clicks
                // replace this request, even if they return to the same section.
                if (Connected && CurrentSection != MonitorSection.Remote)
                    await Task.Delay(65, read.Token);
                read.Token.ThrowIfCancellationRequested();
                await RenderAsync();
            }
            catch (Exception) when (read.IsCancellationRequested) { }
            finally { pageRead = null; }
        }
    }

    // Only read functions run on the worker. Their callers build controls on the
    // UI thread. A late value or error belongs to the old page and must not escape.
    private Task<T> ReadForPageAsync<T>(Func<T> read) =>
        ReadForPageAsync(_ => Task.FromResult(read()));

    private async Task<T> ReadForPageAsync<T>(Func<CancellationToken, Task<T>> read)
    {
        // Shared helpers also participate in writes. Keep those reads with the
        // command that owns them, outside the navigation cancellation scope.
        if (renderWait == null) return await read(Token);
        var token = pageRead?.Token ?? Token;
        try
        {
            var result = await Task.Run(() => read(token), token);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is not OperationCanceledException)
        {
            throw new OperationCanceledException(null, ex, token);
        }
    }

    private async Task YieldToNavigationAsync()
    {
        if (pageRead == null) return;
        var token = pageRead.Token;
        await Task.Yield();
        token.ThrowIfCancellationRequested();
    }

    // Called within an active operation (for example after saving a preset).
    private Task NavigateAsync(MonitorSection section)
    {
        CurrentSection = section;
        SyncModePoll();
        selectSection(section);
        PageScroll.ChangeView(null, 0, null, true);
        return RenderAsync();
    }

    /// <summary>
    /// 只在「画面」页且已连接时才让定时器跑。离开这一页、断开连接或还没渲染完就彻底停掉，
    /// 不做「定时器空转、回调里再 return」那种假省事——空转本身也是要醒一次消息循环的。
    /// </summary>
    private void SyncModePoll()
    {
        bool wanted = ready && panelVisible && !disposed && Connected && CurrentSection == MonitorSection.Picture;
        if (wanted == modeSync.IsEnabled) return;
        if (wanted) modeSync.Start();
        else modeSync.Stop();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (working) return;
        adb.InvalidateCapabilities();
        await RequestPageAsync();
    }

    private async Task<bool> ModeChangedAsync(CancellationToken token)
    {
        try
        {
            var hdr = await Task.Run(WindowsHdrState.TryRead, token);
            if (hdr != hdrShown) return true;
            var text = await Task.Run(() => adb.ShellAsync(["settings", "get", "global", "picture_mode"], token), token);
            return int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var mode) && pictureModeShown != mode;
        }
        catch (Exception ex) when (token.IsCancellationRequested || ex is IOException or TimeoutException
            or OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { return false; }
    }

    private async void ModeSync_Tick(object? sender, object e)
    {
        if (disposed || !panelVisible || modeCheck != null || working || connectionCheck != null ||
            !Connected || CurrentSection != MonitorSection.Picture || pictureModeBox is null) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var box = pictureModeBox;
        modeCancellation = cancellation;
        bool changed;
        try
        {
            modeCheck = ModeChangedAsync(cancellation.Token);
            changed = await modeCheck;
        }
        finally
        {
            modeCheck = null;
            modeCancellation = null;
        }
        if (changed && !cancellation.IsCancellationRequested && !working && panelVisible && Connected && box == pictureModeBox)
            await RequestPageAsync();
    }

    private void ControlRow(string title, FrameworkElement control)
    {
        pendingValues.Remove(title, out var placeholder);
        if (sectionHost == null) RevealThrough(title);
        var row = CreateRow(title, control, control is TextBlock, control is ComboBox or NumberBox);
        Control? input = control is ComboBox picker ? picker : (control as Grid)?.Children.OfType<Slider>().FirstOrDefault();
        if (input != null)
        {
            if (systemUi.AnimationsEnabled)
                row.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            input.IsEnabledChanged += (_, _) => row.Opacity = input.IsEnabled ? 1 : .72;
        }
        if (systemUi.AnimationsEnabled && placeholder?.Invoke() is { } bar)
            RevealValue((Grid)row.Child, control, bar, Math.Min(sectionHost?.Children.Count ?? 0, 6) * 10);
        Add(row);
    }

    private static Border CreateRow(string title, FrameworkElement control, bool reading = false, bool picker = false)
    {
        var label = Label(title);
        label.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"];
        var row = new Grid { ColumnSpacing = 16, RowSpacing = 4, MinHeight = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.Children.Add(label);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        row.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < (reading ? 340 : 480);
            row.ColumnDefinitions[0].Width = new GridLength(stacked ? 0 : e.NewSize.Width < 560 ? 126 : 176);
            row.ColumnSpacing = stacked ? 0 : 16;
            row.RowSpacing = stacked ? 6 : 0;
            Grid.SetColumnSpan(label, stacked ? 2 : 1);
            Grid.SetColumn(control, stacked ? 0 : 1);
            Grid.SetRow(control, stacked ? 1 : 0);
            Grid.SetColumnSpan(control, stacked ? 2 : 1);
            if (reading)
            {
                control.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                if (control is TextBlock value) value.TextAlignment = stacked ? TextAlignment.Left : TextAlignment.Right;
            }
            else if (picker)
            {
                control.Width = stacked ? double.NaN : Math.Min(328, e.NewSize.Width - 200);
                control.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            }
        };
        return new Border { Child = row, Padding = new Thickness(0, 3, 0, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["HairlineBrush"] };
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap };
    private void Heading(string text)
    {
        RevealThrough(text);
        Add(CreateHeading(text, ToolsList.Children.Count == 0));
    }

    private static TextBlock CreateHeading(string text, bool first) => new() { Text = text,
        Style = (Style)Application.Current.Resources["SectionTitleTextStyle"], Margin = new Thickness(0, first ? 0 : 14, 0, 2) };

    /// <summary>Adds to the open section, or to the page when no section is open.</summary>
    private void Add(FrameworkElement element) => (sectionHost ?? ToolsList).Children.Add(element);

    private StackPanel SectionContent(string title, bool expanded)
    {
        RevealThrough(title);
        var content = new StackPanel { Spacing = 4 };
        var body = new Border
        {
            Child = content,
            Padding = new Thickness(2, 4, 2, 6),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed
        };
        var chevron = new FontIcon
        {
            Glyph = expanded ? "\uE70E" : "\uE70D",
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BrickBrush"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new TextBlock
        {
            Text = title, Style = (Style)Application.Current.Resources["SectionTitleTextStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(chevron, 1);
        headerGrid.Children.Add(chevron);
        var header = new Button
        {
            Content = headerGrid,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SectionBrush"],
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 9, 16, 9),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        header.Resources["ButtonBackgroundDisabled"] = header.Background;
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

    private Grid ButtonGrid(IEnumerable<(string Label, Func<Task> Action)> entries, int columns, bool compact = false)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        foreach (var item in entries)
        {
            var button = ActionButton(item.Label, item.Action);
            button.MinHeight = 42;
            button.Padding = new Thickness(10, 6, 10, 6);
            if (compact)
                button.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SurfaceSoftBrush"];
            else
                button.Content = new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            grid.Children.Add(button);
        }
        ArrangeButtons(grid, columns, compact);
        return grid;
    }

    private static void ArrangeButtons(Grid grid, int columns, bool compact = false)
    {
        void Arrange(int count)
        {
            if (grid.ColumnDefinitions.Count == count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i = 0; i < count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < grid.Children.Count; i++)
            {
                if (i % count == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn((FrameworkElement)grid.Children[i], i % count);
                Grid.SetRow((FrameworkElement)grid.Children[i], i / count);
            }
        }
        Arrange(columns);
        if (!compact) grid.SizeChanged += (_, e) =>
            Arrange(e.NewSize.Width >= columns * 118 ? columns : columns == 4 ? 2 : 1);
    }

    private void Buttons(IEnumerable<(string Label, Func<Task> Action)> entries, int columns = 3) =>
        Add(ButtonGrid(entries, columns));

    private static Grid SliderLayout(FrameworkElement track, FrameworkElement value)
    {
        var editor = new Grid { ColumnSpacing = 9, MinHeight = 34 };
        editor.ColumnDefinitions.Add(new ColumnDefinition());
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        editor.Children.Add(track);
        Grid.SetColumn(value, 1);
        editor.Children.Add(value);
        return editor;
    }

    private void Range(string title, int min, int max, int current, Func<int, Task> apply, bool fineTune = false)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = current, StepFrequency = 1,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, title);
        var valueLabel = NumberMotion.Readout(slider, systemUi);
        int committed = current, revision = 0;
        async Task CommitAsync()
        {
            revision++;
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
        if (fineTune)
        {
            // A 1000-unit gain range can have more values than the track has
            // pixels. Keep single steps reachable without widening the row.
            slider.SmallChange = slider.LargeChange = 1;
            var readout = new Border
            {
                Child = valueLabel,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(readout, "在数字上滚动鼠标，每格微调 1");
            const int wheelDelta = 120;
            int remainder = 0;
            readout.PointerWheelChanged += async (_, e) =>
            {
                var input = e.GetCurrentPoint(readout).Properties;
                if (input.IsHorizontalMouseWheel || working) return;
                e.Handled = true;
                remainder += input.MouseWheelDelta;
                int steps = remainder / wheelDelta;
                remainder %= wheelDelta;
                if (steps == 0) return;
                int turn = ++revision;
                double target = Math.Clamp(slider.Value + steps, min, max);
                slider.Value = target;
                // Show each tick now, commit only the last tick in a burst.
                await Task.Delay(200);
                if (turn != revision || slider.Value != target || !slider.IsLoaded || !panelVisible || disposed) return;
                if (working) slider.Value = committed;
                else await CommitAsync();
            };
            valueLabel = readout;
        }
        ControlRow(title, SliderLayout(slider, valueLabel));
    }

    // 页面、遥控菜单和组件详情共享 ToolsList 和 sectionHost，始终串行绘制。
    // 导航在进入这个队列前合并。写操作的回读仍等待整个渲染队列结束。
    private Task RenderAsync() => EnqueueRenderAsync(RenderPageAsync);

    private Task EnqueueRenderAsync(Func<Task> body)
    {
        if (Token.IsCancellationRequested) return Task.CompletedTask;
        queuedBody = body;
        if (renderWait is { } pending) return pending.Task;
        var wait = new TaskCompletionSource();
        renderWait = wait;
        _ = PumpRendersAsync(wait);
        return wait.Task;
    }

    private async Task PumpRendersAsync(TaskCompletionSource wait)
    {
        Exception? failure = null;
        try
        {
            while (queuedBody is { } body && !Token.IsCancellationRequested)
            {
                queuedBody = null;
                try { await body(); }
                // 一次失败不能让排队的那次跟着丢：等待者拿到的是同一个 Task，
                // 直接跳出去会把别人的异常报给排队的那个请求，它就再也不会重绘了。
                catch (Exception ex) { failure ??= ex; }
            }
        }
        finally
        {
            // 先放掉 renderWait 再完成：续体里再调 RenderAsync 时应该另起一轮，而不是等自己。
            renderWait = null;
            if (failure == null) wait.TrySetResult(); else wait.TrySetException(failure);
        }
    }

    private void PreparePage()
    {
        ToolsList.Children.Clear();
        pictureModeBox = null;
        pictureModeShown = null;
        bool connection = CurrentSection == MonitorSection.Connection;
        Network.Visibility = connection ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = Sections.First(item => item.Section == CurrentSection).Title;
        SavePreset.Style = CurrentSection is MonitorSection.Picture or MonitorSection.Games or MonitorSection.Sources
            ? PrimaryAction : (Style)Application.Current.Resources["PanelButtonStyle"];
        RefreshPage.Visibility = connection ? Visibility.Collapsed : Visibility.Visible;
        CompanionHeader.Visibility = connection && Connected ? Visibility.Visible : Visibility.Collapsed;
        SectionCard.Visibility = !connection || Connected ? Visibility.Visible : Visibility.Collapsed;
        bool loading = Connected && CurrentSection != MonitorSection.Remote;
        Notice.Text = connection ? "" : loading ? $"正在读取{PageTitle.Text}…" : $"已连接 · {wirelessModel}";
        ShowPlaceholders();
    }

    private async Task RenderPageAsync()
    {
        if (Token.IsCancellationRequested) return;
        if (pageRead == null) PreparePage();
        var page = CurrentSection;
        if (page == MonitorSection.Connection)
        {
            if (Connected) await RenderCompanionPageAsync();
            else Notice.Text = "";
            return;
        }
        if (page == MonitorSection.Presets)
        {
            await RenderPresetsAsync();
            return;
        }
        if (!Connected) return;

        string loadingNotice = Notice.Text;
        if (page == MonitorSection.Light)
        {
            await LightAsync();
        }
        else if (page is MonitorSection.Picture or MonitorSection.Games)
        {
            var fields = page == MonitorSection.Picture ? PictureSettings.Picture : PictureSettings.Game;
            Dictionary<string,int> values;
            try { values = await ReadForPageAsync(ct => PictureSettings.ReadAsync(adb, fields, ct)); }
            catch (IOException ex) { values = []; Notice.Text = ex.Message; }
            if (page == MonitorSection.Picture)
            {
                hdrShown = await ReadForPageAsync(WindowsHdrState.TryRead);
                void Controls(params string[] keys)
                {
                    foreach (var key in keys.Where(values.ContainsKey))
                    {
                        var field = PictureSettings.Picture.Single(f => f.Key == key);
                        // The firmware reports -1 for an item it has no value for yet; it still
                        // gets a picker so the first selection can be made from here. A picture
                        // mode the manufacturer did not name (FreeSync switches to one) is shown
                        // as the firmware value instead of vanishing from the page.
                        if (field.Accepts(values[key]) || (field.Key == "picture_mode" && values[key] is >= 0 and <= 255))
                            Setting(field, values[key]);
                        else if (values[key] < 0) Setting(field, null);
                    }
                }

                InSection("画面与亮度", () =>
                {
                    Controls(BrightnessFields);
                    // 只有 Windows 真在输出 HDR 时才提示；本机 18 号在 SDR 下同样是「标准」，不能拿编号判断。
                    if (hdrShown == true)
                        Add(Label("当前是 HDR 信号：下拉里是 HDR 标准 / HDR 游戏 / HDR 电影（18 / 16 / 17）；"
                            + "关掉 HDR 后会换回标准 / 游戏 / 电影。"));
                });

                await YieldToNavigationAsync();
                await InSectionAsync("色彩", async () =>
                {
                    Controls(ColorFields);
                    if (values.TryGetValue("picture_color_temperature", out var temperature) &&
                        temperature == PictureSettings.CustomTemperature)
                    {
                        await ShowGainsAsync(() =>
                            ReadForPageAsync(ct => PictureSettings.ReadAsync(adb, PictureSettings.ColorGain, ct)));
                    }
                });

                await YieldToNavigationAsync();
                await InSectionAsync("运动与响应", async () =>
                {
                    Controls("picture_dynamic_definition", PictureSettings.Response.Key);
                    // 上游 core.py 的禁用清单：当前模式不生效时这一项直接不摆，只留一句说明。
                    bool memcSupported = true;
                    int memcMode = 0;
                    if (values.TryGetValue("picture_mode", out var modeValue))
                    {
                        memcMode = modeValue;
                        memcSupported = PictureSettings.SupportsMemc(modeValue);
                    }
                    if (memcSupported)
                    {
                        Controls("tv_picture_advance_video_mjc_effect");
                        // 上游 pages.py 的原话。
                        Add(Label("运动补偿：仅支持电影/游戏等非标准模式；需关闭 FreeSync、320Hz/DLG 且输入信号 ≤ 120Hz 时生效。"));
                    }
                    else
                    {
                        Add(Label($"当前画面模式（{ModeLabel(memcMode)}）不支持运动补偿，该项已隐藏。"));
                    }
                    Controls(PictureSettings.Mode320.Key, PictureSettings.FreeSync.Key);
                    var memory = await FreeSyncMemoryAsync();
                    var toggle = new CheckBox
                    {
                        Content = "FreeSync 模式记忆：打开前记住画面模式，关闭后自动切回",
                        IsChecked = memory.Enabled,
                        Margin = new Thickness(0, 4, 0, 2)
                    };
                    toggle.Click += async (_, _) =>
                        await WorkAsync(() => SetFreeSyncMemoryAsync(toggle.IsChecked == true));
                    Add(toggle);
                    if (values.ContainsKey(PictureSettings.Mode320.Key))
                        Add(Label("320Hz 与 FreeSync 通过改写 EDID 切换，屏幕会短暂黑屏后自行恢复。"
                            + (memory.Enabled ? "" : "开启 FreeSync 会把画面模式切到游戏，关闭后需要自己选回原来的模式。")));
                    if (values.ContainsKey("tv_picture_advance_video_mjc_effect"))
                        Add(Label("运动补偿只在电影、游戏等非标准模式生效，且需要关闭 FreeSync 与 320Hz。"));
                });

                await FirmwareReadingsAsync();
                ClearPlaceholders();
                Add(ActionButton("恢复当前模式默认值", ResetPictureAsync));
            }
            else
            {
                var watched = await ReadForPageAsync(adb.ObservedSettingsAsync);
                foreach (var field in fields)
                {
                    if (values.TryGetValue(field.Key, out int current)) Setting(field, current);
                    else if (field.AllowFirstSelection && watched.Contains(field.Key)) Setting(field, null);
                }
            }
        }
        else if (page == MonitorSection.Sources) await SourcesAsync();
        else if (page == MonitorSection.Remote) Remote();
        else if (page == MonitorSection.Maintenance) await DeviceToolsAsync();
        if (Notice.Text == loadingNotice) Notice.Text = $"已连接 · {wirelessModel}";
    }

    private async Task LightAsync()
    {
        ScreenLight? light;
        try { light = await ReadForPageAsync(ct => MonitorLight.ReadAsync(adb, ct)); }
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

        Setting(MonitorLight.Mode, light.Mode);
        if (light.Mode is 0 or 2) Setting(MonitorLight.Illumination, light.Illumination + 1);
        if (light.Mode == 0) Setting(MonitorLight.Temperature, light.Temperature);
        if (light.Mode == 2) Setting(MonitorLight.ColorValue, light.Color);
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

    private FreeSyncMemory? freeSyncMemory;

    /// <summary>
    /// FreeSync 打开后电视会把自己锁在游戏模式，关闭时不会自己退回去。记忆存在本地、
    /// 每台显示器一份：打开前记下当时的画面模式，关闭后把它写回去。
    /// </summary>
    private async Task<FreeSyncMemory> FreeSyncMemoryAsync()
    {
        if (freeSyncMemory != null) return freeSyncMemory;
        try
        {
            var path = await DeviceFileAsync("freesync-memory");
            freeSyncMemory = await ReadForPageAsync(() =>
                File.Exists(path) ? JsonFiles.Read<FreeSyncMemory>(path) : new FreeSyncMemory());
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            freeSyncMemory = new FreeSyncMemory();
        }
        return freeSyncMemory;
    }

    private async Task SaveFreeSyncMemoryAsync(FreeSyncMemory memory)
    {
        freeSyncMemory = memory;
        JsonFiles.Write(await DeviceFileAsync("freesync-memory"), memory);
    }

    private async Task SetFreeSyncMemoryAsync(bool enabled)
    {
        var memory = await FreeSyncMemoryAsync();
        memory.Enabled = enabled;
        await SaveFreeSyncMemoryAsync(memory);
        if (!enabled) { Notice.Text = "已关闭 FreeSync 模式记忆。"; return; }
        bool on = (await PictureSettings.ReadAdaptiveAsync(adb, Token))?.FreeSync == true;
        Notice.Text = on
            ? "已开启模式记忆。FreeSync 现在是开着的，先关一次再打开，才会记下开启前的画面模式。"
            : "已开启模式记忆，下次打开 FreeSync 前会先记住当前画面模式。";
    }

    private async Task<int?> CurrentPictureModeAsync()
    {
        var text = (await adb.ShellAsync(["settings", "get", "global", Mode], Token)).Trim();
        return int.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var mode) ? mode : null;
    }

    private async Task FirmwareReadingsAsync()
    {
        // Tone mapping only exists inside an HDR picture mode; showing it in SDR invites
        // changing a value that has no visible effect until the panel switches on its own.
        HdrReading? reading = null;
        try { reading = await ReadForPageAsync(ct => MonitorHdr.ReadAsync(adb, ct)); }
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

    // 画面模式在固件里是编号，菜单只暴露三项：SDR 下是标准/游戏/电影，HDR 信号下换成
    // HDR 标准 / HDR 游戏 / HDR 电影。这台固件（MiTV-MFFU1）的 HDR 编号是 18 / 16 / 17：
    // 菜单里 16 显示「HDR 游戏」，而且 MiTVSettings 里根本没有「HDR 图片」这个字符串，
    // 只有 HDR标准/HDR游戏/HDR电影/HDR艳丽。上游 PICTURE_SCENE_NAMES 的 15/16 是另一套机型。
    //
    // 24-43 不是画面模式，是 HDR 标准/游戏/电影下面的「预制场景」（picture_preset_scenario）：
    // 游戏类 24-28（SDR）/ 29-33（HDR），PC 类 34-38（SDR）/ 39-43（HDR），PC 项即
    // AdobeRGB / DCI-P3 / CG / 暗房 / sRGB。这些在电视菜单里确实存在，必须保留。
    // 名字能对上本机 MiTVSettings 的 scene_mode_* 就用本机叫法，对不上的沿用上游。
    private static readonly Dictionary<int, string> PictureModes = new()
    {
        [9] = "电影", [10] = "游戏", [14] = "标准",
        [11] = "杜比视界明亮", [12] = "杜比视界柔和", [13] = "自定义",
        [15] = "HDR 艳丽", [16] = "HDR 游戏", [17] = "HDR 电影", [18] = "HDR 标准",
        [19] = "杜比视界游戏", [20] = "IMAX",
        [21] = "FILMMAKER MODE", [22] = "HDR 显示器", [23] = "HDR FILMMAKER MODE",
        [24] = "SDR 游戏 FPS", [25] = "SDR 游戏 RPG", [26] = "SDR 游戏 RTS",
        [27] = "SDR 游戏 MOBA", [28] = "SDR 游戏 SPT",
        [29] = "HDR 游戏 FPS", [30] = "HDR 游戏 RPG", [31] = "HDR 游戏 RTS",
        [32] = "HDR 游戏 MOBA", [33] = "HDR 游戏 SPT",
        [34] = "SDR PC AdobeRGB", [35] = "SDR PC DCI-P3", [36] = "SDR PC CG",
        [37] = "SDR PC 暗房", [38] = "SDR PC sRGB",
        [39] = "HDR PC AdobeRGB", [40] = "HDR PC DCI-P3", [41] = "HDR PC CG",
        [42] = "HDR PC 暗房", [43] = "HDR PC sRGB", [44] = "HDR VIVID",
        [64] = "标准预设", [65] = "标准预设", [66] = "标准预设", [67] = "标准预设", [68] = "标准预设"
    };

    private static string ModeLabel(int mode) =>
        PictureModes.TryGetValue(mode, out var name) ? name : $"未知模式 {mode}";

    // 实测：Windows 输出 SDR、电视菜单显示「标准」时，picture_mode 是 18。
    // 也就是说这台固件的画面模式编号不区分 SDR / HDR，只有 18/16/17 一套，
    // 菜单按信号给名字加「HDR」前缀。上游表里的 9/10/14 是另一套机型，本机不适用。
    private static readonly (int Value, string Label)[] SdrModeChoices =
        [(18, "标准"), (16, "游戏"), (17, "电影")];
    private static readonly (int Value, string Label)[] HdrModeChoices =
        [(18, "HDR 标准"), (16, "HDR 游戏"), (17, "HDR 电影")];

    // 预制场景就是 picture_mode 自己的档位（写 36 时 g_video__picture_mode 跟着变 36）。
    // 0.4.65 试过做成下拉，除「个人设定」外写进去都对不上，按用户要求撤掉，只保留编号到名字的映射。
    // 预制场景只是父档位下的第二层，软件不区分具体是 MOBA 还是 RPG，统一显示父档位：
    // 游戏类（24-33）归到 16，标准类（34-43）归到 18。编号统一后父档位也只有这两个。
    private static int ParentMode(int mode) => mode switch
    {
        >= 24 and <= 33 => 16,
        >= 34 and <= 43 => 18,
        _ => mode
    };

    // 只会在 HDR 信号下出现的档位。16/17/18 不算：它们在 SDR 下是游戏/电影/标准。
    // 集合本身在 MonitorHdr 里（与 InSceneAsync 共用一份），这里只是判断当前档位。
    private static bool IsHdrOnlyScene(int mode) => MonitorHdr.HdrOnlyScenes.Contains(mode);

    // 和 MonitorHdr.InSceneAsync 同一套三级判断：Windows 说 HDR 就是 HDR；说 SDR 时只有
    // 当前档位属于 HDR 专属场景才按 HDR 摆（电视接了主机的情况）；读不到才用宽集合兜底。
    private (int Value, string Label)[] ModeChoices(int? current)
    {
        // 编号不区分 SDR/HDR（18 在两种信号下都是「标准」），所以只信 Windows 的实际输出；
        // 读不到时才用只在 HDR 下出现的档位兜底。
        int? shown = current is int raw ? ParentMode(raw) : null;
        bool hdr = hdrShown switch
        {
            true => true,
            false => false,
            null => shown is int unknown && IsHdrOnlyScene(unknown)
        };
        return hdr ? HdrModeChoices : SdrModeChoices;
    }

    private static string ChoiceLabel(PictureControl field, int value)
    {
        if (field.Choices?.FirstOrDefault(c => c.Value == value).Label is { } named) return named;
        return field.Key == Mode ? ModeLabel(value) : value.ToString();
    }

    private void Setting(PictureControl field, int? current)
    {
        async Task Apply(int value)
        {
            bool freeSync = field.Key == PictureSettings.FreeSyncKey;
            int? restoreMode = null;
            // FreeSync 一开就把画面锁到游戏模式，所以记忆必须在写入之前取。
            var memory = await FreeSyncMemoryAsync();
            if (freeSync && memory.Enabled)
            {
                bool wasOn = (await PictureSettings.ReadAdaptiveAsync(adb, Token))?.FreeSync == true;
                if (value == 1 && !wasOn)
                {
                    if (await CurrentPictureModeAsync() is int mode)
                    {
                        memory.Previous = mode;
                        await SaveFreeSyncMemoryAsync(memory);
                    }
                }
                else if (value == 0 && wasOn)
                {
                    restoreMode = memory.Previous;
                }
            }
            var read = await PictureSettings.WriteAsync(adb, field, value, Token);
            // 切 EDID 会重新协商链路，等画面恢复后再回读，否则读到的还是切换前的状态。
            if (freeSync)
            {
                if (restoreMode is int target)
                {
                    await adb.ShellAsync(["settings", "put", "global", "picture_mode",
                        target.ToString(System.Globalization.CultureInfo.InvariantCulture)], Token);
                    await PictureSettings.RefreshPictureAsync(adb, Token);
                }
                await Task.Delay(2000, Token);
                await RenderAsync();
            }
            else if (read != value || field.Key is Mode or Temperature or "tv_picture_light_sensor" or MonitorLight.ModeKey)
                await RenderAsync();
            Notice.Text = read == value ? $"{field.Label} · 设置回读 {ChoiceLabel(field, read)}" :
                $"显示器没有接受所选值。{field.Label}仍为 {ChoiceLabel(field, read)}。";
        }
        if (field.Choices == null)
        {
            if (current is int value && field.Accepts(value))
                Range(field.Label, field.Min, field.Max, value, Apply,
                    fineTune: field.Key is "picture_hue" or "picture_saturation" || PictureSettings.ColorGain.Contains(field));
            return;
        }
        var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        // 电视菜单随信号换一套档位：HDR 下是 18/16/17，SDR 下是 14/10/9。只摆当前信号那一套，
        // 免得在 HDR 里点了「标准」却写进 SDR 的 14。
        var options = field.Key == Mode ? ModeChoices(current) : field.Choices;
        // 停在预制场景（24-43）时，一级下拉按父档位选中，具体是哪一项由下面的预制场景下拉表示。
        int? shownMode = field.Key == Mode && current is int rawMode ? ParentMode(rawMode) : current;
        foreach (var option in options) choice.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        choice.SelectedItem = choice.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (int)x.Tag == shownMode);
        if (choice.SelectedItem == null && current.HasValue)
        {
            var firmware = new ComboBoxItem
            {
                Content = field.Key == Mode ? ModeLabel(current.Value) : $"当前固件档位 · {current}",
                Tag = current.Value, IsEnabled = false
            };
            choice.Items.Add(firmware);
            choice.SelectedItem = firmware;
        }
        var confirmed = choice.SelectedItem;
        if (field.Key == Mode)
        {
            pictureModeBox = choice;
            pictureModeShown = current;
        }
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

    private Task ShowMenuAsync() => EnqueueRenderAsync(async () =>
    {
        ToolsList.Children.Clear();
        var handset = Remote();
        Notice.Text = "正在读取屏上选项…";
        var nodes = await DisplayMenu.ReadAsync(adb, Token);
        if (nodes.Count == 0) { Notice.Text = "固件没有公开当前菜单的文字。请看显示器，用方向键和确定键操作。"; return; }
        var menu = new StackPanel { Spacing = 14 };
        menu.Children.Add(new TextBlock { Text = "屏上选项", Style = (Style)Application.Current.Resources["SectionTitleTextStyle"] });
        menu.Children.Add(ButtonGrid(nodes.Select(node => (node.Selected ? "✓ " + node.Label : node.Label,
            (Func<Task>)(async () =>
            {
                await DisplayMenu.SelectAsync(adb, node, Token);
                await Task.Delay(300, Token);
                await ShowMenuAsync();
            }))), 2));
        ToolsList.Children.Remove(handset);
        ToolsList.Children.Add(SplitViewRow(handset, menu, 304));
        Notice.Text = "已读取当前菜单。";
    });

    private async Task KeyAsync(string key)
    {
        await adb.ShellAsync(["input", "keyevent", "KEYCODE_" + key], Token);
        Notice.Text = "已发送遥控按键。";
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
        ClearPlaceholders();
        StopConnectionMonitoring();
        lifetime.Cancel();
        try { openDialog?.Hide(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        try
        {
            var draining = Task.WhenAll(activeWork?.Task ?? Task.CompletedTask, connectionCheck ?? Task.CompletedTask,
                modeCheck ?? Task.CompletedTask);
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
        ClearPlaceholders();
        disposed = true;
        StopConnectionMonitoring();
        connectionTimer.Tick -= ConnectionTimer_Tick;
        modeSync.Stop();
        modeSync.Tick -= ModeSync_Tick;
        lifetime.Cancel();
        adb.Dispose();
        lifetime.Dispose();
    }
}

/// <summary>The FreeSync mode memory a single display keeps on this computer.</summary>
internal sealed class FreeSyncMemory
{
    public bool Enabled { get; set; }

    /// <summary>The picture mode the television was in before FreeSync was switched on.</summary>
    public int? Previous { get; set; }
}
