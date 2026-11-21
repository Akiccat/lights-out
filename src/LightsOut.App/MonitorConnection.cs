using LightsOut.App.MonitorTools;
using LightsOut.Core;
using Microsoft.UI.Xaml;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    private readonly DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private static readonly string KeepAliveFile = Path.Combine(ProductPaths.Root, "local", "monitor", "keep-alive.json");
    private string? monitoredAddress;
    private Task? connectionCheck;
    private CancellationTokenSource? checkCancellation;
    private bool connectionChanged;
    private bool WaitingToReconnect => monitoredAddress != null && adb.Device == null;

    private void InitializeConnectionMonitoring()
    {
        if (File.Exists(KeepAliveFile))
        {
            try { KeepConnection.IsChecked = JsonFiles.Read<bool>(KeepAliveFile); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        }
        KeepConnection.Click += async (_, _) => await WorkAsync(async () =>
        {
            var wasWaiting = WaitingToReconnect;
            StopConnectionMonitoring();
            if (wasWaiting) adb.Dispose();
            StartConnectionMonitoring();
            ShowDevice();
            if (wasWaiting) await RenderAsync();
            JsonFiles.Write(KeepAliveFile, KeepConnection.IsChecked == true);
        });
        connectionTimer.Tick += ConnectionTimer_Tick;
    }

    private void StartConnectionMonitoring()
    {
        if (KeepConnection.IsChecked != true || adb.Device == null) return;
        monitoredAddress = adb.Device;
        connectionTimer.Start();
    }

    private void StopConnectionMonitoring()
    {
        connectionTimer.Stop();
        monitoredAddress = null;
        checkCancellation?.Cancel();
    }

    private async void ConnectionTimer_Tick(object? sender, object e)
    {
        if (working || connectionCheck != null || monitoredAddress is not { } address || lifetime.IsCancellationRequested) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        checkCancellation = cancellation;
        try
        {
            connectionCheck = CheckConnectionAsync(address, cancellation.Token);
            await connectionCheck;
        }
        finally
        {
            connectionCheck = null;
            checkCancellation = null;
        }
        if (connectionChanged && !working && !lifetime.IsCancellationRequested)
            await WorkAsync(() => Task.CompletedTask);
    }

    private async Task CheckConnectionAsync(string address, CancellationToken token)
    {
        bool wasConnected = adb.Device != null;
        try
        {
            if (wasConnected) { await adb.PingAsync(token); return; }
            wirelessModel = await adb.ConnectAsync(address, token, waitForAuthorization: false);
            CompanionStatus.Text = "尚未检测";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            if (!wasConnected) return;
            adb.Dispose();
        }
        deviceKey = null;
        selectedPreset = null;
        connectionChanged = true;
        ShowDevice();
    }

    private async Task DetectCompanionAsync()
    {
        CompanionStatus.Text = "正在检测…";
        try
        {
            var protocol = await MonitorCompanion.ProtocolAsync(adb, Token);
            CompanionStatus.Text = protocol switch
            {
                null => "未安装",
                1 => "已安装 · 通信正常（协议 1）",
                _ => $"已安装 · 协议 {protocol} 与此版本不兼容"
            };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            CompanionStatus.Text = "检测失败 · " + ex.Message;
        }
    }

    private async Task InstallAndCheckCompanionAsync()
    {
        await adb.InstallPackageAsync(MonitorCompanion.Package, Token);
        await DetectCompanionAsync();
        await RenderAsync();
        Notice.Text = CompanionStatus.Text;
    }

    private async void CheckCompanion_Click(object sender, RoutedEventArgs e) => await WorkAsync(DetectCompanionAsync);
    private async void InstallCompanion_Click(object sender, RoutedEventArgs e) => await WorkAsync(InstallAndCheckCompanionAsync);
}
