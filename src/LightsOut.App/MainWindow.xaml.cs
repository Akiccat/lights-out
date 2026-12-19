using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using LightsOut.Core;
using LightsOut.Windows;
using global::Windows.Graphics;
using Alignment = LightsOut.Core.Alignment;

namespace LightsOut.App;

public sealed partial class MainWindow : Window
{
    private static readonly string Config = Path.Combine(ProductPaths.Root, "local", "settings.json");
    private static readonly string[] PositionNames = ["左上","上中","右上","左中","居中","右中","左下","下中","右下"];
    private ProfileSettings preferences = null!;
    private readonly ToggleButton[] positions = new ToggleButton[9];
    private bool initialized, editing, busy, closed;
    private ActiveSession? active;
    private SessionView? view;
    private Guid? pending, watched;
    private DisplayInfo? Monitor => (Displays.SelectedItem as ComboBoxItem)?.Tag as DisplayInfo;
    private WindowInfo? Game => (Games.SelectedItem as ComboBoxItem)?.Tag as WindowInfo;
    private LayoutRequest? request;
    private WindowScaling Scaling => LaunchMode ? WindowScaling.PositionOnly :
        ScalingChoice.SelectedItem == ResizeChoice ? WindowScaling.DirectUnlock : WindowScaling.ThumbnailOnly;
    private string? scalingError;
    private MonitorPanel? monitorPage;
    private bool monitorConnected;
    private bool closing, cleanupFinished, checkingOnActivation;
    private readonly CancellationTokenSource windowLifetime = new();
    private readonly Border sidebarMarker = new();
    private readonly long markerCallback;
    private readonly Dictionary<NavigationViewItem, Border> markerSlots = [];
    private Border? activeMarkerSlot;
    private readonly Dictionary<MonitorSection, NavigationViewItem> monitorItems = [];
    private Alignment alignment;
    private RelativePosition? freePosition;
    private enum UpdatePhase { Idle, Checking, UpToDate, Available, Downloading, Staging, Failed }
    private UpdatePhase updatePhase;
    private UpdateRelease? newerRelease;
    private int updatePercent;
    private string updateNotice = "";
    private bool updateRunning;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Lights Out · 关灯 · {App.ReleaseVersion}";
        ToolTipService.SetToolTip(UpdateButton, $"当前版本 {App.ReleaseVersion}");
        ConfigureConsole();
        var dpi = DesktopCatalog.WindowDpi(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min(work.Width, (int)Math.Round(1176 * dpi / 96d));
        var height = Math.Min(work.Height, (int)Math.Round(794 * dpi / 96d));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        AppWindow.Closing += async (_, e) =>
        {
            if (cleanupFinished) return;
            if (busy) { wallpaperPrompt?.TrySetCanceled(); decision?.TrySetCanceled(); gameWait?.Cancel(); e.Cancel = true; return; }
            if (monitorPage == null) return;
            e.Cancel = true;
            await CloseAfterCleanupAsync();
        };
        Closed += (_, _) =>
        {
            closed = true;
            windowLifetime.Cancel();
            windowLifetime.Dispose();
            MonitorNav.UnregisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, markerCallback);
            monitorPage?.Dispose();
            monitorPage = null;
            MonitorHost.Content = null;
        };
        sidebarMarker.Style = (Style)ConsoleRoot.Resources["SidebarMarker"];
        markerCallback = MonitorNav.RegisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, (_, _) => UpdateSidebarMarker());
        SetNavigationLabel(ScaleNav, (string)ScaleNav.Content);
        SetNavigationLabel(MonitorNav, (string)MonitorNav.Content);
        // ComboBox 模板会把按下事件标记为已处理，XAML 事件接不到，所以用 AddHandler 强制订阅：
        // 必须在弹窗展开之前把列表刷新好，否则展开后重建 ItemsSource 会让弹窗闪一下甚至收起。
        Games.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(GamesPointerPressed), true);
        Games.DropDownClosed += (_, _) => gamesScannedAt = 0;
        Displays.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(DisplaysPointerPressed), true);
        WorkspaceNav.SelectedItem = ScaleNav;
        var loadIssue = LoadSettings();
        ScalingChoice.SelectedItem = preferences.Scaling switch
        {
            WindowScaling.PositionOnly => LaunchChoice,
            WindowScaling.DirectUnlock => ResizeChoice,
            _ => PictureChoice
        };
        PreferBorderless.IsChecked = preferences.PreferBorderless;
        for (var i = 0; i < positions.Length; i++)
        {
            var button = new ToggleButton { Content = PositionNames[i], Tag = (Alignment)i,
                Style = (Style)Application.Current.Resources["PositionKeyStyle"] };
            Grid.SetColumn(button, i % 3); Grid.SetRow(button, i / 3);
            button.Click += (_, _) => { alignment = (Alignment)button.Tag; freePosition = null; Preview(); };
            AlignmentGrid.Children.Add(button);
            positions[i] = button;
        }
        SelectProfile(preferences.SelectedId);
        initialized = true;
        try { RefreshChoices(); } catch (Exception ex) { ShowScaleError(ex.Message); }
        if (loadIssue != null) ShowScaleError(loadIssue);
        var updateFailure = UpdateService.ConsumeLastResult();
        UpdateService.Cleanup();
        if (updateFailure != null) { updatePhase = UpdatePhase.Failed; updateNotice = "上次更新失败：" + updateFailure; }
        else if (UpdateService.PortableBlockReason() == null) _ = CheckUpdatesAsync(silent: true);
        RenderUpdate();
        Activated += async (_, e) =>
        {
            if (!closed && !closing && !busy && !checkingOnActivation && e.WindowActivationState != WindowActivationState.Deactivated)
            {
                checkingOnActivation = true;
                try { await ReadSessionAsync(loadIssue); loadIssue = null; }
                finally { checkingOnActivation = false; }
            }
        };
    }

    private async Task CloseAfterCleanupAsync()
    {
        if (closing || closed) return;
        closing = true;
        busy = true;
        ConsoleRoot.IsHitTestVisible = false;
        // Leave the native Closing notification before requesting the final close.
        await Task.Yield();
        try { if (monitorPage != null) await monitorPage.ShutdownAsync(); }
        finally { cleanupFinished = true; if (!closed) Close(); }
    }

    private string? LoadSettings()
    {
        string? warning = null;
        try { preferences = ProfileSettings.Defaults(); }
        catch (Exception ex)
        {
            preferences = new(ProfileSettings.CurrentVersion, "custom", [new("custom", Preset.Custom)], null, [], null);
            warning = "无法读取出厂预设：" + ex.Message;
        }
        if (!File.Exists(Config)) return warning;
        try
        {
            preferences = ProfileSettings.Load(Config, preferences);
            return warning;
        }
        catch (Exception) { return "设置文件无法读取，已使用默认布局。"; }
    }

    private void Adapt(bool narrow)
    {
        Grid.SetColumn(PreviewPane, narrow ? 0 : 1); Grid.SetRow(PreviewPane, narrow ? 1 : 0);
        RightCol.Width = narrow ? new GridLength(0) : new GridLength(1.08, GridUnitType.Star);
        Body.ColumnSpacing = narrow ? 0 : 54;
        Body.RowSpacing = narrow ? 18 : 0;
        Inputs.Spacing = narrow ? 18 : 26;
        TargetPlate.Spacing = narrow ? 14 : 24;
        PreviewPlate.Spacing = narrow ? 12 : 18;
        PreviewPane.Margin = narrow ? new Thickness(0) : new Thickness(0, 5, 0, 0);
    }

    private void RefreshChoices()
    {
        RefreshDisplays();
        RefreshGames();
        SetPanelDiagonal();
        RefreshPresetList();
        Preview();
    }

    /// <summary>
    /// 点开「目标显示器」时重新枚举一次。显示器可能被插拔、分辨率或主副屏身份变化，列表必须是最新的。
    /// </summary>
    private void DisplaysDropDownOpened(object sender, object e) => ScanDisplays();

    /// <summary>
    /// 每次展开都核对游戏文件或刷新运行窗口。关闭后重置去重时间，快速重开也重新检查。
    /// </summary>
    private void GamesDropDownOpened(object sender, object e) => ScanGames();

    private void GamesPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!Games.IsDropDownOpen) ScanGames();
    }

    private void DisplaysPointerPressed(object sender, PointerRoutedEventArgs e) => ScanDisplays();

    // 按下时先扫一遍，下拉弹窗打开时就已经是最新列表；DropDownOpened 只作键盘展开的兜底。
    // 两条路径用时间戳去重，避免一次点击扫两遍窗口。
    private long gamesScannedAt, displaysScannedAt;

    private void ScanGames()
    {
        var now = Environment.TickCount64;
        if (gamesScannedAt != 0 && now - gamesScannedAt < 400) return;
        gamesScannedAt = now;
        try { RefreshGames(); } catch (Exception ex) { ShowScaleError(ex.Message); }
    }

    private void ScanDisplays()
    {
        var now = Environment.TickCount64;
        if (now - displaysScannedAt < 400) return;
        displaysScannedAt = now;
        try
        {
            var previous = Monitor;
            RefreshDisplays();
            if (Monitor != previous) UpdateDisplayLayout();
            else Preview();
        }
        catch (Exception ex) { ShowScaleError(ex.Message); }
    }

    private void RefreshDisplays()
    {
        var displayId = Monitor?.DeviceId ?? preferences.DeviceId;
        editing = true;
        try
        {
            var monitors = DesktopCatalog.Displays().Select(d => new ComboBoxItem { Tag = d,
                Content = $"{d.FriendlyName} · {d.Bounds.Width} × {d.Bounds.Height}  {d.DeviceName.Split('\\').Last()}{(d.IsPrimary ? " · 主屏" : "")}" }).ToList();
            Displays.ItemsSource = monitors;
            Displays.SelectedItem = monitors.FirstOrDefault(d => ((DisplayInfo)d.Tag).DeviceId == displayId) ?? monitors.FirstOrDefault();
        }
        finally { editing = false; }
    }

    private void ScalingChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!initialized || editing) return;
        try { RefreshGames(); Preview(); }
        catch (Exception ex) { ShowScaleError(ex.Message); }
    }

    private void RefreshGames(bool selectProgram = false)
    {
        var previous = Game;
        var previousFile = SelectedGamePath;
        editing = true;
        try
        {
            if (LaunchMode)
                RefreshLaunchGames(selectProgram ? null : previousFile);
            else
            {
                var games = DesktopCatalog.Windows().Where(g => !g.IsMinimized && g.Identity.ProcessName != "LightsOut.Host")
                    .OrderByDescending(g => g.Identity.ProcessName == preferences.GameProcess)
                    .Select(g => new ComboBoxItem { Tag = g, Content = $"{g.Title}  ·  {g.Identity.ProcessName} ({g.Identity.ProcessId}){(g.IsFullscreen ? "  · 置顶全屏" : "")}" }).ToList();
                var selected = games.FirstOrDefault(g => ((WindowInfo)g.Tag).Identity == previous?.Identity);
                if (previousFile != null)
                {
                    var name = Path.GetFileNameWithoutExtension(previousFile);
                    var matches = games.Where(item => item.Tag is WindowInfo w &&
                        name.Equals(w.Identity.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                        previousFile.Equals(WindowedGame.PreviewPath(w), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (matches.Length == 1) selected = matches[0];
                }
                Games.ItemsSource = games;
                Games.SelectedItem = selected;
            }
        }
        finally
        {
            editing = false;
            if (LaunchMode || Game != previous) Preview();
        }
    }

    private void SetPanelDiagonal()
    {
        var inches = Monitor is { } d ? preferences.Panels.GetValueOrDefault(d.DeviceId, 31.5) : 31.5;
        Diagonal.Text = inches.ToString("G", CultureInfo.CurrentCulture);
    }

    private void Preview()
    {
        if (!initialized || editing) return;
        EndPreviewDrag();
        UpdateAlignmentButtons();
        request = null;
        scalingError = null;
        ChooseGame.Visibility = LaunchMode ? Visibility.Visible : Visibility.Collapsed;
        PreferBorderless.Visibility = LaunchMode && !GameControlsFrame ? Visibility.Visible : Visibility.Collapsed;
        GameHeading.Text = LaunchMode ? "游戏" : "游戏窗口";
        Games.PlaceholderText = LaunchMode ? "选择之前添加的游戏" : "选择游戏窗口";
        ShowGamePicker(LaunchMode && Games.Items.Count == 0);
        try
        {
            var monitor = Monitor ?? throw new ArgumentException("请选择目标显示器。");
            if (!double.TryParse(Diagonal.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var inches) || !double.IsFinite(inches) || inches <= 0)
                throw new ArgumentException("请输入有效的面板对角线。");
            var candidate = ReadLayout(inches);
            var plan = LayoutCalculator.Calculate(monitor.Bounds, candidate);
            var size = plan.ClientArea;
            var scale = Math.Min(320d / monitor.Bounds.Width, 180d / monitor.Bounds.Height);
            PanelCanvas.Width = monitor.Bounds.Width * scale; PanelCanvas.Height = monitor.Bounds.Height * scale;
            GameArea.Visibility = Visibility.Visible;
            GameArea.Width = size.Width * scale; GameArea.Height = size.Height * scale;
            PlacePreview(monitor.Bounds, plan, scale);
            SizeDiagram.SetReadout(plan.EstimatedDiagonalInches);
            RequestSize.Text = $"{size.Width} × {size.Height} px";
            Dimensions.Text = $"{plan.AspectLabel}  ·  约 {plan.EstimatedDiagonalInches:F1} 英寸  ·  {plan.EstimatedWidthCm:F1} × {plan.EstimatedHeightCm:F1} cm";
            preferences.Panels[monitor.DeviceId] = inches;
            request = candidate;
            if (!LaunchMode && Game is { } game)
                (_, scalingError) = WindowController.PlanScaling(game.ClientArea, monitor.Bounds, size,
                    Displays.Items.OfType<ComboBoxItem>().Select(item => (DisplayInfo)item.Tag), Scaling);
            ShowScaleError(!LaunchMode && Game is { IsFullscreen: true }
                ? "请先退出独占全屏或取消窗口置顶。" : scalingError);
        }
        catch (Exception ex)
        {
            GameArea.Visibility = Visibility.Collapsed;
            BlackMargins.Text = "";
            RequestSize.Text = "尺寸待确定"; Dimensions.Text = ex.Message;
            ShowScaleError(ex.Message);
        }
        ShowSelection(request is { } layout ? EditedProfile(layout).Label : SelectedProfile.Label, Monitor);
        RenderActions();
    }

    private void ShowScaleError(string? message)
    {
        ScaleError.Message = message ?? "";
        ScaleError.IsOpen = !string.IsNullOrWhiteSpace(message);
    }

    private void RenderActions()
    {
        var idle = active == null && !pending.HasValue;
        var editable = idle && !busy;
        var canDrag = editable && request != null && (GameArea.Width < PanelCanvas.Width || GameArea.Height < PanelCanvas.Height);
        if (!canDrag) EndPreviewDrag();
        PanelCanvas.IsHitTestVisible = canDrag;
        DragHint.Visibility = canDrag ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(Scope, canDrag ? "拖动画面调整位置" : null);
        PresetPicker.IsEnabled = DisplayPicker.IsEnabled = editable;
        Games.IsEnabled = editable && (!LaunchMode || Games.Items.Count > 0);
        Displays.IsEnabled = PresetGroups.IsEnabled = Presets.IsEnabled = editable;
        WidthInput.IsEnabled = HeightInput.IsEnabled = Diagonal.IsEnabled = editable;
        ScalingChoice.IsEnabled = ChooseGame.IsEnabled = PreferBorderless.IsEnabled = editable;
        var allowClip = Scaling == WindowScaling.DirectUnlock;
        Clip.Visibility = allowClip ? Visibility.Visible : Visibility.Collapsed;
        Clip.IsEnabled = editable && allowClip;
        SizeMode.IsEnabled = TargetInches.IsEnabled = RatioChoice.IsEnabled = RatioText.IsEnabled = editable;
        SaveProfile.IsEnabled = CopyProfile.IsEnabled = editable && request != null;
        DeleteProfile.IsEnabled = editable && preferences.Profiles.Count > 1;
        foreach (var button in positions) button.IsEnabled = editable;
        ApplyButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.IsEnabled = editable && request != null &&
            (LaunchMode ? SelectedGamePath != null : Game is { IsFullscreen: false } && scalingError == null);
        PauseButton.Visibility = view is { Ready: true, Shrink: false } ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Content = view?.Paused == true ? "继续关灯" : "暂停关灯";
        RestoreButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.Content = pending.HasValue ? "重试恢复" : "恢复窗口";
        if (view?.RestoreShortcut is { } shortcut && !pending.HasValue)
            RestoreButton.Content = $"恢复窗口 ({shortcut})";
        RestoreButton.IsEnabled = PauseButton.IsEnabled = !busy;
        if (busy) ScaleError.IsOpen = false;
        RenderUpdate();
    }

    private void RenderUpdate()
    {
        var enabled = !busy && !updateRunning;
        switch (updatePhase)
        {
            case UpdatePhase.Checking: UpdateButton.Content = "检查中…"; enabled = false; break;
            case UpdatePhase.UpToDate: UpdateButton.Content = "已是最新"; break;
            case UpdatePhase.Available: UpdateButton.Content = $"更新到 {newerRelease!.Version}"; break;
            case UpdatePhase.Downloading: UpdateButton.Content = $"下载中 {updatePercent}%"; enabled = false; break;
            case UpdatePhase.Staging: UpdateButton.Content = "正在安装…"; enabled = false; break;
            case UpdatePhase.Failed when newerRelease != null: UpdateButton.Content = $"重试更新 {newerRelease.Version}"; break;
            default: UpdateButton.Content = "检查更新"; break;
        }
        UpdateButton.IsEnabled = enabled;
        UpdateNote.Text = updatePhase == UpdatePhase.UpToDate ? "" : updateNotice;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (busy || updateRunning) return;
        if (updatePhase is UpdatePhase.Available or UpdatePhase.Failed && newerRelease != null)
        { await InstallUpdateAsync(); return; }
        await CheckUpdatesAsync(silent: false);
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        if (updateRunning) return;
        if (UpdateService.PortableBlockReason() is { } blocked)
        { updatePhase = UpdatePhase.Failed; updateNotice = blocked; RenderUpdate(); return; }
        updateRunning = true;
        updatePhase = UpdatePhase.Checking;
        updateNotice = silent ? "" : "正在检查更新…";
        RenderUpdate();
        try
        {
            var release = await UpdateService.FetchNewerAsync(windowLifetime.Token);
            if (closed) return;
            newerRelease = release;
            if (release is null)
            {
                updatePhase = UpdatePhase.UpToDate;
                updateNotice = $"已是最新版本 {App.ReleaseVersion}";
            }
            else
            {
                updatePhase = UpdatePhase.Available;
                updateNotice = $"发现新版本 {release.Version}（当前 {App.ReleaseVersion}）";
            }
        }
        catch (OperationCanceledException) when (closed) { return; }
        catch (Exception ex)
        {
            updatePhase = UpdatePhase.Failed;
            newerRelease = null;
            updateNotice = silent ? "" : "检查更新失败：" + ex.Message;
        }
        finally
        {
            updateRunning = false;
            if (!closed) RenderUpdate();
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (newerRelease is not { } release || updateRunning || busy) return;
        if (active != null || pending.HasValue)
        { updateNotice = "请先恢复窗口并结束当前关灯会话，再应用更新。"; RenderUpdate(); return; }
        if (UpdateService.PortableBlockReason() is { } blocked)
        { updatePhase = UpdatePhase.Failed; updateNotice = blocked; RenderUpdate(); return; }

        updateRunning = true;
        busy = true;
        updatePhase = UpdatePhase.Downloading;
        updatePercent = 0;
        updateNotice = $"正在下载 {release.AssetName}";
        RenderActions();
        var progress = new Progress<int>(percent =>
        {
            if (closed) return;
            updatePercent = percent;
            if (updatePhase == UpdatePhase.Downloading) RenderUpdate();
        });
        try
        {
            await UpdateService.DownloadAsync(release, progress, windowLifetime.Token);
            if (closed) return;
            updatePhase = UpdatePhase.Staging;
            updateNotice = "正在校验并解压更新包…";
            RenderUpdate();
            await Task.Run(() => UpdateService.Stage(release, windowLifetime.Token), windowLifetime.Token);
            updateNotice = "正在重启并应用更新…";
            RenderUpdate();
            UpdateService.LaunchUpdater(release, Environment.ProcessId);
            busy = false;
            updateRunning = false;
            Close();
        }
        catch (Exception ex)
        {
            busy = false;
            updateRunning = false;
            if (closed) return;
            updatePhase = UpdatePhase.Failed;
            updateNotice = "更新失败：" + ex.Message;
            RenderActions();
        }
    }

    private async Task ReadSessionAsync(string? error = null)
    {
        try
        {
            active = SessionConnection.Current();
            view = null;
            pending = active == null ? HostClient.PendingRecovery() : null;
            if (active is { } session)
            {
                if (session.Shrink && !busy) { await CloseAfterCleanupAsync(); return; }
                var reply = await SessionConnection.SendAsync(session, "GetStatus");
                if (closed || active?.Id != session.Id) return;
                view = reply.View;
                if (watched != session.Id) { watched = session.Id; _ = ObserveExitAsync(session); }
                if (!reply.Success) error ??= reply.Message;
            }
        }
        catch (Exception ex) { error ??= ex.Message; }
        if (closed) return;
        RenderActions();
        if (error != null) ShowScaleError(error);
    }

    private async Task ObserveExitAsync(ActiveSession session)
    {
        try
        {
            using var host = Process.GetProcessById(session.HostProcessId);
            if (host.StartTime.ToUniversalTime().Ticks == session.HostStartUtcTicks) await host.WaitForExitAsync(windowLifetime.Token);
        }
        catch (OperationCanceledException) when (closed) { return; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (closed || busy || watched != session.Id) return;
        watched = null;
        string? error = null;
        try
        {
            var report = JsonFiles.Read<SessionReport>(SessionConnection.ReportPath);
            if (report.Id == session.Id && report.Recovery is { Success: false }) error = report.Reason + " · " + report.Recovery.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        await ReadSessionAsync(error);
    }

    private TaskCompletionSource? wallpaperPrompt;
    private bool wallpaperReminderSeen;

    private static bool WallpaperEngineRunning()
    {
        using var current = Process.GetCurrentProcess();
        foreach (var name in new[] { "wallpaper32", "wallpaper64" })
        {
            var players = Process.GetProcessesByName(name);
            try
            {
                foreach (var player in players)
                {
                    try { if (player.SessionId == current.SessionId && !player.HasExited) return true; }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            finally { foreach (var player in players) player.Dispose(); }
        }
        return false;
    }

    private async Task ShowWallpaperReminderAsync()
    {
        if (wallpaperReminderSeen || !WallpaperEngineRunning()) return;
        wallpaperPrompt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkspaceNav.IsEnabled = false;
        WallpaperNotice.Visibility = Visibility.Visible;
        ContinueBlackout.Focus(FocusState.Programmatic);
        try { await wallpaperPrompt.Task; wallpaperReminderSeen = true; }
        finally
        {
            wallpaperPrompt = null;
            WallpaperNotice.Visibility = Visibility.Collapsed;
            WorkspaceNav.IsEnabled = true;
        }
    }

    private void CancelWallpaper_Click(object sender, RoutedEventArgs e) => wallpaperPrompt?.TrySetCanceled();
    private void ContinueBlackout_Click(object sender, RoutedEventArgs e) => wallpaperPrompt?.TrySetResult();
    private void LaunchDecision_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        decision?.TrySetCanceled();
    }

    private void WallpaperNotice_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        wallpaperPrompt?.TrySetCanceled();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyButton.IsEnabled || Monitor is not { } monitor || request is not { } layout) return;
        var game = Game;
        var scaling = Scaling;
        busy = true; RenderActions();
        try
        {
            if (LaunchMode && SelectedGamePath is { } path) CheckGameFile(path);
            await ShowWallpaperReminderAsync();
            var profile = EditedProfile(layout);
            if (LaunchMode)
            {
                (game, scaling) = await PrepareGameAsync(monitor, layout, profile);
            }
            else
            {
                if (game == null) throw new InvalidOperationException("请选择游戏窗口。");
                PersistProfile(profile, game.Identity.ProcessName);
            }
            // 保留预设的鼠标偏好，仅在主动改变游戏窗口大小时应用。
            var result = await HostClient.ApplyAsync(game, monitor, layout, true,
                profile.Clip && scaling == WindowScaling.DirectUnlock, scaling);
            busy = false;
            if (result.Success)
            {
                WindowController.BringToForeground(game.Identity.Handle);
                await CloseAfterCleanupAsync(); return;
            }
            await ReadSessionAsync(result.Message);
        }
        catch (OperationCanceledException) { busy = false; await ReadSessionAsync(); }
        catch (Exception ex) { busy = false; await ReadSessionAsync(ex.Message); }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e) => await ControlAsync(false);
    private async void Restore_Click(object sender, RoutedEventArgs e) => await ControlAsync(true);
    private async Task ControlAsync(bool restore)
    {
        if (busy) return;
        busy = true; RenderActions();
        var retryId = restore ? pending : null;
        string? error = null;
        string? recoveryMessage = null;
        try
        {
            if (retryId is Guid id) recoveryMessage = await HostClient.RecoverAsync(id);
            else if (active != null)
            {
                var reply = await SessionConnection.SendAsync(active, restore ? "StopAndRestore" : "Toggle");
                if (!reply.Success) error = reply.Message;
                if (restore && reply.Success) SizeDiagram.Calibrate();
            }
        }
        catch (Exception ex) { error = ex.Message; }
        busy = false;
        await ReadSessionAsync(error);
        if (!closed && pending == retryId && !ScaleError.IsOpen && recoveryMessage != null)
            ShowScaleError(recoveryMessage);
    }

    private void SetNavigationLabel(NavigationViewItem item, string title)
    {
        if (item.Tag is string) AttachSectionColors(item);
        var slot = new Border { Width = 3, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Tag = item.Tag };
        markerSlots.Add(item, slot);
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        label.Children.Add(slot);
        label.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        item.Content = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, title);
    }

    private void UpdateSidebarMarker()
    {
        var selected = WorkspaceNav.SelectedItem as NavigationViewItem;
        if (selected?.Tag is string && !MonitorNav.IsExpanded) selected = MonitorNav;
        var slot = selected == null ? null : markerSlots.GetValueOrDefault(selected);
        if (slot == activeMarkerSlot) return;
        var previous = activeMarkerSlot;
        if (activeMarkerSlot != null) activeMarkerSlot.Child = null;
        activeMarkerSlot = slot;
        if (slot != null) slot.Child = sidebarMarker;
        MoveSectionMarker(previous, slot);
    }

    private void UpdateMonitorMenus(bool connected)
    {
        if (monitorConnected == connected) return;
        monitorConnected = connected;
        bool onMonitor = MonitorHost.Visibility == Visibility.Visible;
        if (!connected)
        {
            if (onMonitor) WorkspaceNav.SelectedItem = MonitorNav;
            MonitorNav.MenuItems.Clear();
            MonitorNav.IsExpanded = false;
            return;
        }
        foreach (var (section, title) in MonitorPanel.Sections)
        {
            if (!monitorItems.TryGetValue(section, out var item))
            {
                item = new NavigationViewItem { Tag = section.ToString() };
                SetNavigationLabel(item, title);
                monitorItems.Add(section, item);
            }
            MonitorNav.MenuItems.Add(item);
        }
        if (onMonitor) SelectMonitorSection(monitorPage?.CurrentSection ?? MonitorSection.Connection);
    }

    private void SelectMonitorSection(MonitorSection section)
    {
        if (!monitorConnected) { WorkspaceNav.SelectedItem = MonitorNav; return; }
        MonitorNav.IsExpanded = true;
        WorkspaceNav.SelectedItem = monitorItems[section];
    }

    private async void WorkspaceChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (closing || closed || ScaleWorkspace == null) return;
        UpdateSidebarMarker();
        if (args.SelectedItem is not NavigationViewItem item) return;
        bool child = Enum.TryParse<MonitorSection>(item.Tag as string, out var section);
        bool monitor = child || item == MonitorNav;
        ScaleWorkspace.Visibility = monitor ? Visibility.Collapsed : Visibility.Visible;
        MonitorHost.Visibility = monitor ? Visibility.Visible : Visibility.Collapsed;
        if (!monitor)
        {
            monitorPage?.HideSection();
            return;
        }
        if (monitorPage == null)
        {
            monitorPage = new MonitorPanel(AppWindow.Id,
                requested => { if (MonitorHost.Visibility == Visibility.Visible) SelectMonitorSection(requested); },
                enabled => MonitorNav.IsEnabled = enabled, UpdateMonitorMenus);
            MonitorHost.Content = monitorPage;
        }
        await monitorPage.ShowSectionAsync(section);
    }

    private void Edited(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || editing) return;
        Preview();
        if (LaunchMode && SelectedGamePath is { } path)
        {
            try { CheckGameFile(path); SaveLaunchSelection(path); }
            catch (Exception ex) { ShowScaleError(ex.Message); }
        }
    }
    private void ScalingOption_Click(object sender, RoutedEventArgs e) => Preview();
    private void DisplayChanged(object sender, SelectionChangedEventArgs e) => UpdateDisplayLayout();
    private void UpdateDisplayLayout()
    {
        if (!initialized || editing) return;
        editing = true;
        try { SetPanelDiagonal(); }
        finally { editing = false; }
        RefreshPresetList();
        Preview();
    }
}
