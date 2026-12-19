using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private bool LaunchMode => ScalingChoice.SelectedItem == LaunchChoice;
    private string? SelectedGamePath => (Games.SelectedItem as ComboBoxItem)?.Tag as string;
    private bool GameControlsFrame => SelectedGamePath is { } path && WindowedGame.GameControlsFrame(path);
    private CancellationTokenSource? gameWait;
    private TaskCompletionSource<bool>? decision;

    private void RefreshLaunchGames(string? previousFile)
    {
        var next = preferences.RefreshLaunchHistory();
        var history = next.LaunchHistory ?? [];
        var running = WindowedGame.RunningPaths(history);
        var duplicateNames = history.GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var games = history.Select(path =>
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var label = running.Contains(path) ? $"{name}  ·  正在运行" : name;
            if (duplicateNames.Contains(name)) label += $"  ·  {Path.GetDirectoryName(path)}";
            var item = new ComboBoxItem { Tag = path, Content = label };
            ToolTipService.SetToolTip(item, path);
            return item;
        }).ToList();
        // 键盘展开时菜单可能已显示。列表未变就沿用原来的项，避免打断正在进行的选择。
        if (Games.ItemsSource is List<ComboBoxItem> old &&
            old.Select(item => (item.Tag, item.Content)).SequenceEqual(games.Select(item => (item.Tag, item.Content))))
            games = old;
        else
            Games.ItemsSource = games;
        Games.SelectedItem = games.FirstOrDefault(item =>
            string.Equals((string)item.Tag, previousFile ?? next.LaunchPath, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(next, preferences)) return;
        JsonFiles.Write(Config, next);
        preferences = next;
    }

    private void SaveLaunchSelection(string path)
    {
        var next = preferences.RefreshLaunchHistory(path) with
        {
            Scaling = WindowScaling.PositionOnly, PreferBorderless = PreferBorderless.IsChecked == true
        };
        if (next == preferences) return;
        JsonFiles.Write(Config, next);
        preferences = next;
    }

    private async Task<string> PickGameAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id) { CommitButtonText = "选择游戏" };
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync() ?? throw new OperationCanceledException();
        if (!WindowedGame.ValidPath(file.Path)) throw new ArgumentException("请选择本机的游戏主程序（.exe）。");
        return file.Path;
    }

    private async void ChooseGame_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        busy = true;
        RenderActions();
        string? notice = null;
        try
        {
            SaveLaunchSelection(await PickGameAsync());
            RefreshGames(selectProgram: true);
            Preview();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { notice = ex.Message; }
        finally { busy = false; await ReadSessionAsync(notice); }
    }

    private void CancelGameWait_Click(object sender, RoutedEventArgs e) => gameWait?.Cancel();
    private void CancelLaunch_Click(object sender, RoutedEventArgs e) => decision?.TrySetCanceled();
    private void RestartGame_Click(object sender, RoutedEventArgs e) => decision?.TrySetResult(false);
    private void KeepGame_Click(object sender, RoutedEventArgs e) => decision?.TrySetResult(true);

    private async Task<bool> KeepWindowAsync(WindowInfo game, PixelRect target, bool canKeep, bool canRestart)
    {
        var area = game.ClientArea;
        DecisionTitle.Text = $"{game.Identity.ProcessName}  ·  当前 {area.Width} × {area.Height}，已选 {target.Width} × {target.Height}";
        DecisionHint.Text = !canRestart
            ? "游戏没有按选定尺寸打开。可以只缩放画面，保留游戏里的分辨率。"
            : (canKeep ? "只缩放画面可以继续玩，不用重启。" : "") + "想让游戏按新尺寸启动，请先保存进度再重启。";
        KeepGame.Visibility = canKeep ? Visibility.Visible : Visibility.Collapsed;
        RestartGame.Visibility = canRestart ? Visibility.Visible : Visibility.Collapsed;
        decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LaunchDecision.Visibility = Visibility.Visible;
        CancelLaunch.Focus(FocusState.Programmatic);
        try { return await decision.Task; }
        finally
        {
            decision = null;
            LaunchDecision.Visibility = Visibility.Collapsed;
        }
    }

    private static void CheckLaunchTarget(DisplayInfo monitor)
    {
        HostClient.CheckAvailable();
        if (SessionConnection.Current() != null || HostClient.PendingRecovery() != null)
            throw new InvalidOperationException("已有其他关灯会话或待恢复记录，已停止应用。");
        if (!DesktopCatalog.Displays().Any(d => d.DeviceId == monitor.DeviceId &&
            d.DeviceName == monitor.DeviceName && d.Bounds == monitor.Bounds))
            throw new InvalidOperationException("显示器或分辨率已变化，请刷新目标显示器。");
    }

    private static bool CanScaleOriginal(WindowInfo game, DisplayInfo monitor, PixelRect target) =>
        !game.IsFullscreen && (!game.IsMaximized || game.ClientArea == monitor.Bounds) &&
        WindowController.PlanScaling(game.ClientArea, monitor.Bounds, target,
            [monitor], WindowScaling.ThumbnailOnly).UseThumbnail;

    private static bool SameSize(PixelRect source, PixelRect target) =>
        source.Width == target.Width && source.Height == target.Height;

    private bool PreviouslyManaged(WindowInfo game, string path, DisplayInfo monitor, PixelRect target)
    {
        if (preferences.Scaling != WindowScaling.PositionOnly || !string.Equals(preferences.LaunchPath, path, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            var last = JsonFiles.Read<SessionReport>(SessionConnection.ReportPath).Projection;
            return last != null && last.Window == game.Identity && last.DisplayId == monitor.DeviceId &&
                SameSize(last.Source, game.ClientArea) && SameSize(last.Target, target) &&
                last.Maximized == game.IsMaximized && last.Topmost == game.IsTopmost;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private async Task<(WindowInfo Game, WindowScaling Scaling)> PrepareGameAsync(
        DisplayInfo monitor, LayoutRequest layout, SizeProfile profile)
    {
        var target = LayoutCalculator.Calculate(monitor.Bounds, layout).ClientArea;
        var path = SelectedGamePath ?? throw new InvalidOperationException("请选择游戏文件。");
        CheckGameFile(path);
        var name = Path.GetFileNameWithoutExtension(path);
        CheckLaunchTarget(monitor);
        using var running = WindowedGame.FindRunning(path);
        var current = running == null ? null : (WindowedGame.MainWindowOf(running)
            ?? throw new InvalidOperationException("游戏正在启动或已最小化。等游戏窗口显示后，再点「应用关灯」。"));

        var navigationEnabled = MonitorNav.IsEnabled;
        MonitorNav.IsEnabled = false;
        try
        {
            if (current != null)
            {
                // 路径用于寻找进程，能否直接接管始终以本次读到的实际客户区为准。
                if (SameSize(current.ClientArea, target))
                {
                    if (current.IsFullscreen || current.IsMaximized && current.ClientArea != target)
                        throw new InvalidOperationException("当前窗口已匹配预设，但处于置顶全屏或最大化状态，无法移动。");
                    PersistProfile(profile, name, path);
                    return (current, WindowScaling.PositionOnly);
                }
                var canKeep = CanScaleOriginal(current, monitor, target);
                if ((canKeep && PreviouslyManaged(current, path, monitor, target)) ||
                    await KeepWindowAsync(current, target, canKeep, canRestart: true))
                {
                    CheckLaunchTarget(monitor);
                    PersistProfile(profile, name, path);
                    return (current, WindowScaling.ThumbnailOnly);
                }
            }

            CheckGameFile(path);
            var launch = WindowedGame.PrepareLaunch(path, target, PreferBorderless.IsChecked == true);
            CheckLaunchTarget(monitor);
            PersistProfile(profile, name, path);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(windowLifetime.Token);
            gameWait = wait;
            CancelGameWait.Visibility = Visibility.Visible;
            if (running != null && current != null)
                await WindowedGame.RequestExitAsync(running, current, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            CheckLaunchTarget(monitor);
            launch();
            var game = await WindowedGame.WaitForWindowAsync(path, target, wait.Token);
            if (game.IsFullscreen || !SameSize(game.ClientArea, target))
            {
                Activate();
                await Task.Delay(500, wait.Token);
                game = WindowedGame.RefreshWindow(game);
            }
            wait.Token.ThrowIfCancellationRequested();
            CheckLaunchTarget(monitor);
            if (!game.IsFullscreen && SameSize(game.ClientArea, target)) return (game, WindowScaling.PositionOnly);
            if (!CanScaleOriginal(game, monitor, target))
                throw new InvalidOperationException($"游戏开成了 {game.ClientArea.Width} × {game.ClientArea.Height}，无法按所选尺寸等比显示。游戏仍在运行。");
            await KeepWindowAsync(game, target, canKeep: true, canRestart: false);
            return (game, WindowScaling.ThumbnailOnly);
        }
        finally
        {
            gameWait = null;
            CancelGameWait.Visibility = Visibility.Collapsed;
            MonitorNav.IsEnabled = navigationEnabled;
        }
    }

    private void CheckGameFile(string path)
    {
        if (WindowedGame.ValidPath(path)) return;
        RefreshGames();
        throw new FileNotFoundException("找不到这个游戏，已从列表移除。请重新选择游戏文件。");
    }
}
