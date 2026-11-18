using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Windowing;
using LightsOut.Core;
using LightsOut.Windows;
using global::Windows.Graphics;
using Alignment = LightsOut.Core.Alignment;

namespace LightsOut.App;

internal sealed record Settings(int Version, Preset Preset, Alignment[] Positions, int Width, int Height,
    string? DeviceId, Dictionary<string, double> Panels, string? GameProcess, bool Clip);

public sealed partial class MainWindow : Window
{
    private static readonly string Config = Path.Combine(ProductPaths.Root, "local", "settings.json");
    private static readonly string[] PositionNames = ["左上","上中","右上","左中","居中","右中","左下","下中","右下"];
    private Settings preferences = new(1, Preset.Overwatch, [Alignment.Center, Alignment.Center, Alignment.Center],
        2560, 1440, null, [], null, false);
    private readonly ToggleButton[] positions = new ToggleButton[9];
    private bool initialized, editing, busy, closed;
    private ActiveSession? active;
    private SessionView? view;
    private Guid? pending, watched;
    private DisplayInfo? Monitor => (Displays.SelectedItem as ComboBoxItem)?.Tag as DisplayInfo;
    private WindowInfo? Game => (Games.SelectedItem as ComboBoxItem)?.Tag as WindowInfo;
    private LayoutRequest? request;
    private string? inputError;
    private Preset CurrentPreset => (Preset)Math.Max(0, Presets.SelectedIndex);

    public MainWindow()
    {
        InitializeComponent();
        var dpi = DesktopCatalog.WindowDpi(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min(work.Width, (int)Math.Round(960 * dpi / 96d));
        var height = Math.Min(work.Height, (int)Math.Round(794 * dpi / 96d));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
        AppWindow.Closing += (_, e) => { if (busy) e.Cancel = true; };
        Closed += (_, _) => closed = true;
        Body.SizeChanged += (_, e) => Adapt(e.NewSize.Width < 660);
        var loadIssue = LoadSettings();
        for (var i = 0; i < positions.Length; i++)
        {
            var button = new ToggleButton { Content = PositionNames[i], Tag = (Alignment)i,
                HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
            Grid.SetColumn(button, i % 3); Grid.SetRow(button, i / 3);
            button.Click += (_, _) => { preferences.Positions[(int)CurrentPreset] = (Alignment)button.Tag; Preview(); };
            AlignmentGrid.Children.Add(button);
            positions[i] = button;
        }
        Presets.SelectedIndex = (int)preferences.Preset;
        WidthInput.Text = preferences.Width.ToString();
        HeightInput.Text = preferences.Height.ToString();
        Clip.IsChecked = preferences.Clip;
        initialized = true;
        try { RefreshChoices(); } catch (Exception ex) { Status.Text = ex.Message; }
        if (loadIssue != null) Status.Text = loadIssue;
        Activated += async (_, e) =>
        {
            if (!closed && !busy && e.WindowActivationState != WindowActivationState.Deactivated)
            {
                await ReadSessionAsync(loadIssue);
                loadIssue = null;
            }
        };
    }

    private string? LoadSettings()
    {
        if (!File.Exists(Config)) return null;
        try
        {
            var saved = JsonFiles.Read<Settings>(Config);
            if (saved.Version != 1 || !Enum.IsDefined(saved.Preset) || saved.Positions?.Length != 3
                || !saved.Positions.All(Enum.IsDefined) || saved.Panels == null || saved.Width <= 0 || saved.Height <= 0
                || saved.Panels.Values.Any(v => !double.IsFinite(v) || v <= 0))
                throw new InvalidDataException();
            preferences = saved;
            return null;
        }
        catch (Exception) { return "设置文件无法读取，已使用默认布局。"; }
    }

    private void Adapt(bool narrow)
    {
        Grid.SetColumn(PreviewPane, narrow ? 0 : 1); Grid.SetRow(PreviewPane, narrow ? 1 : 0);
        RightCol.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Body.ColumnSpacing = narrow ? 0 : 16;
    }

    private void RefreshChoices()
    {
        var gameId = Game?.Identity;
        var displayId = Monitor?.DeviceId ?? preferences.DeviceId;
        editing = true;
        try
        {
            var monitors = DesktopCatalog.Displays().Select(d => new ComboBoxItem { Tag = d,
                Content = $"{d.FriendlyName} · {d.Bounds.Width} × {d.Bounds.Height}  {d.DeviceName.Split('\\').Last()}{(d.IsPrimary ? " · 主屏" : "")}" }).ToList();
            Displays.ItemsSource = monitors;
            Displays.SelectedItem = monitors.FirstOrDefault(d => ((DisplayInfo)d.Tag).DeviceId == displayId) ?? monitors.FirstOrDefault();
            var games = DesktopCatalog.Windows().Where(g => !g.IsMinimized && g.Identity.ProcessName != "LightsOut.Host")
                .OrderByDescending(g => g.Identity.ProcessName == preferences.GameProcess)
                .Select(g => new ComboBoxItem { Tag = g, Content = $"{g.Title}  ·  {g.Identity.ProcessName} ({g.Identity.ProcessId})" }).ToArray();
            Games.ItemsSource = games;
            Games.SelectedItem = games.FirstOrDefault(g => ((WindowInfo)g.Tag).Identity == gameId);
            SetPanelDiagonal();
        }
        finally { editing = false; }
        Preview();
    }

    private void SetPanelDiagonal()
    {
        var inches = Monitor is { } d ? preferences.Panels.GetValueOrDefault(d.DeviceId, 31.5) : 31.5;
        Diagonal.Text = inches.ToString("G", CultureInfo.CurrentCulture);
    }

    private void Preview()
    {
        if (!initialized || editing) return;
        var preset = CurrentPreset;
        CustomInputs.Visibility = preset == Preset.Custom ? Visibility.Visible : Visibility.Collapsed;
        var align = preferences.Positions[(int)preset];
        for (var i = 0; i < positions.Length; i++) positions[i].IsChecked = i == (int)align;
        request = null;
        try
        {
            var monitor = Monitor ?? throw new ArgumentException("请选择目标显示器。");
            if (!double.TryParse(Diagonal.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var inches) || !double.IsFinite(inches) || inches <= 0)
                throw new ArgumentException("请输入有效的面板对角线。");
            int w = 0, h = 0;
            if (preset == Preset.Custom && (!int.TryParse(WidthInput.Text, out w) || !int.TryParse(HeightInput.Text, out h)))
                throw new ArgumentException("自定义宽度和高度需要填写整数。");
            var candidate = new LayoutRequest(preset, align, w, h, inches);
            var plan = LayoutCalculator.Calculate(monitor.Bounds, candidate);
            var size = plan.ClientArea;
            var scale = Math.Min(320d / monitor.Bounds.Width, 180d / monitor.Bounds.Height);
            PanelCanvas.Width = monitor.Bounds.Width * scale; PanelCanvas.Height = monitor.Bounds.Height * scale;
            GameArea.Visibility = Visibility.Visible;
            GameArea.Width = size.Width * scale; GameArea.Height = size.Height * scale;
            Canvas.SetLeft(GameArea, (size.X - monitor.Bounds.X) * scale);
            Canvas.SetTop(GameArea, (size.Y - monitor.Bounds.Y) * scale);
            RequestSize.Text = $"{size.Width} × {size.Height} px";
            Dimensions.Text = $"{plan.AspectLabel}  ·  约 {plan.EstimatedDiagonalInches:F1} 英寸  ·  {plan.EstimatedWidthCm:F1} × {plan.EstimatedHeightCm:F1} cm";
            preferences.Panels[monitor.DeviceId] = inches;
            request = candidate;
            inputError = null;
        }
        catch (Exception ex)
        {
            GameArea.Visibility = Visibility.Collapsed;
            RequestSize.Text = "尺寸待确定"; inputError = Dimensions.Text = ex.Message;
        }
        RenderActions();
    }

    private void RenderActions()
    {
        var idle = active == null && !pending.HasValue;
        var editable = idle && !busy;
        Games.IsEnabled = Displays.IsEnabled = RefreshButton.IsEnabled = Presets.IsEnabled = editable;
        WidthInput.IsEnabled = HeightInput.IsEnabled = Diagonal.IsEnabled = Clip.IsEnabled = editable;
        foreach (var button in positions) button.IsEnabled = editable;
        ApplyButton.Visibility = ShrinkButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.IsEnabled = ShrinkButton.IsEnabled = !busy && Game != null && request != null;
        PauseButton.Visibility = view is { Ready: true, Shrink: false } ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Content = view?.Paused == true ? "继续关灯" : "暂停关灯";
        RestoreButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.Content = pending.HasValue ? "重试恢复" : "恢复窗口";
        RestoreButton.IsEnabled = PauseButton.IsEnabled = !busy;
        if (idle && !busy) Status.Text = inputError ?? (Game == null ? "请选择游戏窗口" : "可以应用布局");
    }

    private async Task ReadSessionAsync(string? notice = null)
    {
        try
        {
            active = SessionConnection.Current();
            view = null;
            pending = active == null ? HostClient.PendingRecovery() : null;
            if (active is { } session)
            {
                if (session.Shrink && !busy) { Close(); return; }
                var reply = await SessionConnection.SendAsync(session, "GetStatus");
                if (closed || active?.Id != session.Id) return;
                view = reply.View;
                if (watched != session.Id) { watched = session.Id; _ = ObserveExitAsync(session); }
                notice ??= view is null ? reply.Message : $"{view.State}  ·  请求 {view.Requested.Width} × {view.Requested.Height}  ·  实际 {(view.Actual is { } a ? $"{a.Width} × {a.Height}" : "等待回读")}";
            }
            else if (pending.HasValue) notice ??= "检测到待恢复的窗口记录。";
        }
        catch (Exception ex) { notice ??= ex.Message; }
        if (closed) return;
        RenderActions();
        if (!string.IsNullOrWhiteSpace(notice)) Status.Text = notice;
    }

    private async Task ObserveExitAsync(ActiveSession session)
    {
        try
        {
            using var host = Process.GetProcessById(session.HostProcessId);
            if (host.StartTime.ToUniversalTime().Ticks == session.HostStartUtcTicks) await host.WaitForExitAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (closed || busy || watched != session.Id) return;
        watched = null;
        string notice = "上一次关灯会话已结束";
        try
        {
            var report = JsonFiles.Read<SessionReport>(SessionConnection.ReportPath);
            if (report.Id == session.Id && report.Recovery != null) notice = report.Reason + " · " + report.Recovery.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        await ReadSessionAsync(notice);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (busy || Game is not { } game || Monitor is not { } monitor || request is not { } layout) return;
        var shrink = ReferenceEquals(sender, ShrinkButton);
        busy = true; RenderActions(); Status.Text = "正在保存窗口并应用布局…";
        try
        {
            preferences = preferences with { Preset = layout.Preset, DeviceId = monitor.DeviceId,
                Width = layout.Preset == Preset.Custom ? layout.Width!.Value : preferences.Width,
                Height = layout.Preset == Preset.Custom ? layout.Height!.Value : preferences.Height,
                Clip = Clip.IsChecked == true, GameProcess = game.Identity.ProcessName };
            JsonFiles.Write(Config, preferences);
            var result = await HostClient.ApplyAsync(game, monitor, layout, shrink, preferences.Clip);
            busy = false;
            if (result.Success && shrink) { Close(); return; }
            await ReadSessionAsync(result.Success ? null : result.Message);
        }
        catch (Exception ex) { busy = false; await ReadSessionAsync(ex.Message); }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e) => await ControlAsync(false);
    private async void Restore_Click(object sender, RoutedEventArgs e) => await ControlAsync(true);
    private async Task ControlAsync(bool restore)
    {
        if (busy) return;
        busy = true; RenderActions(); string? message = null;
        try
        {
            if (restore && pending is Guid id) message = await HostClient.RecoverAsync(id);
            else if (active != null)
            {
                Status.Text = restore ? "正在恢复原窗口…" : "正在更新关灯状态…";
                var reply = await SessionConnection.SendAsync(active, restore ? "StopAndRestore" : "Toggle");
                if (restore || !reply.Success) message = reply.Message;
            }
        }
        catch (Exception ex) { message = ex.Message; }
        busy = false;
        await ReadSessionAsync(message);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try { RefreshChoices(); } catch (Exception ex) { Status.Text = ex.Message; }
    }
    private void Edited(object sender, SelectionChangedEventArgs e) => Preview();
    private void PresetChanged(object sender, SelectionChangedEventArgs e) => Preview();
    private void SizeEdited(object sender, TextChangedEventArgs e) => Preview();
    private void ClipEdited(object sender, RoutedEventArgs e) => Preview();
    private void DisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || editing) return;
        SetPanelDiagonal(); Preview();
    }
}
