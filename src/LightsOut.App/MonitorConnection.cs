using LightsOut.App.MonitorTools;
using LightsOut.Core;
using Microsoft.UI.Xaml;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);
    private readonly DispatcherTimer connectionTimer = new() { Interval = HeartbeatInterval };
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
        connectionTimer.Interval = HeartbeatInterval;
        monitoredAddress = KeepConnection.IsChecked == true ? adb.Device : null;
        if (Connected) connectionTimer.Start();
    }

    private void StopConnectionMonitoring()
    {
        connectionTimer.Stop();
        monitoredAddress = null;
        checkCancellation?.Cancel();
    }

    private async void ConnectionTimer_Tick(object? sender, object e)
    {
        if (working || connectionCheck != null || lifetime.IsCancellationRequested) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        checkCancellation = cancellation;
        try
        {
            connectionCheck = CheckConnectionAsync(cancellation.Token);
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

    private async Task CheckConnectionAsync(CancellationToken token)
    {
        bool hadWireless = adb.Device != null;
        try
        {
            if (hadWireless)
            {
                await adb.CheckConnectionAsync(keepAlive: KeepConnection.IsChecked == true, token);
                return;
            }
            else if (monitoredAddress is { } address)
            {
                wirelessModel = await adb.ConnectAsync(address, token, waitForAuthorization: false);
                connectionTimer.Interval = HeartbeatInterval;
            }
            else return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!hadWireless) adb.Dispose();
            return;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            if (hadWireless && token.IsCancellationRequested) return;
            adb.Dispose();
            if (token.IsCancellationRequested) return;
            if (!hadWireless)
            {
                connectionTimer.Interval = TimeSpan.FromSeconds(Math.Min(300, connectionTimer.Interval.TotalSeconds * 2));
                return;
            }
            if (monitoredAddress == null) connectionTimer.Stop();
        }
        deviceKey = null;
        selectedPreset = null;
        connectionChanged = true;
        ShowDevice();
    }

    private async Task RenderCompanionPageAsync(bool? expectedInstalled = null)
    {
        ToolsList.Children.Add(Label("电视上的应用名为「Lights Out 显示器控制」。它为电脑端读取响应时间、HDR 色调映射和色域等画质参数。"));
        bool installed;
        try { installed = await MonitorCompanion.InstalledAsync(adb, Token); }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ControlRow("安装状态", Label("检测失败"));
            Notice.Text = ex.Message;
            return;
        }
        ControlRow("安装状态", Label(installed ? "已安装" : "未安装"));
        if (installed)
        {
            string status;
            try
            {
                var protocol = await MonitorCompanion.ProtocolAsync(adb, Token);
                status = protocol == 1 ? "正常" : $"协议 {protocol} 与电脑端不兼容";
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { status = ex.Message; }
            ControlRow("组件通信", Label(status));
        }
        ToolsList.Children.Add(ActionButton(installed ? "更新或重新安装组件" : "安装电视端组件", () => ChangeCompanionAsync(install: true)));
        if (installed) ToolsList.Children.Add(ActionButton("卸载电视端组件", () => ChangeCompanionAsync(install: false)));
        Notice.Text = expectedInstalled switch
        {
            true when installed => "已安装，电视已确认。",
            false when !installed => "已卸载，电视已确认。",
            true => "安装命令已结束，电视仍报告组件未安装。",
            false => "卸载命令已结束，电视仍报告组件已安装。",
            null => $"已检测 · {wirelessModel ?? adb.Device}"
        };
    }

    private async Task ChangeCompanionAsync(bool install)
    {
        if (!install && !await ConfirmActionAsync("卸载电视端组件？",
            $"将从 {wirelessModel}（{adb.Device}）移除「Lights Out 显示器控制」及其应用数据。", "卸载")) return;
        Notice.Text = install ? "正在安装电视端组件…" : "正在卸载电视端组件…";
        bool? expected = null;
        try
        {
            if (install) await adb.InstallPackageAsync(MonitorCompanion.Package, Token);
            else await adb.UninstallCompanionAsync(Token);
            expected = install;
        }
        finally
        {
            if (!Token.IsCancellationRequested)
            {
                ToolsList.Children.Clear();
                await RenderCompanionPageAsync(expected);
            }
        }
    }
}
