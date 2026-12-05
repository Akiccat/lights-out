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

    /// <summary>Starts the companion's only screen on the display, which is what clears stopped.</summary>
    private async Task OpenCompanionAsync()
    {
        Notice.Text = "正在电视上打开组件界面…";
        try
        {
            await adb.ShellAsync(["am", "start", "-n", MonitorCompanion.PackageId + "/.MainActivity"], Token);
            await Task.Delay(1500, Token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { Notice.Text = "打开失败：" + ex.Message; return; }
        if (Token.IsCancellationRequested) return;
        ToolsList.Children.Clear();
        await RenderCompanionPageAsync();
    }

    /// <summary>版本栏文字：装的是哪一版，比随包的旧还是新。</summary>
    private static string DescribeVersion(MonitorCompanion.CompanionVersion version) =>
        version.Code == 0 ? "未知（组件较旧，建议更新）"
        : version.Outdated ? $"{version.Describe} · 可更新到 {MonitorCompanion.Bundled.Name}"
        : version.Code > MonitorCompanion.Bundled.Code ? $"{version.Describe} · 比电脑端新"
        : $"{version.Describe} · 最新";

    private async Task RenderCompanionPageAsync(bool? expectedInstalled = null)
    {
        ToolsList.Children.Add(Label("电视上的应用名为「Lights Out 显示器控制」。它常驻电视，重启或 ADB 被系统关掉后会自己把 ADB 重新打开，同时负责读取响应时间、HDR 色调映射和色域等少数画质参数。"));
        bool installed;
        try { installed = await MonitorCompanion.InstalledAsync(adb, Token); }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ControlRow("安装状态", Label("检测失败"));
            Notice.Text = ex.Message;
            return;
        }
        ControlRow("安装状态", Label(installed ? "已安装" : "未安装"));
        MonitorCompanion.CompanionVersion? version = null;
        if (installed)
        {
            string status;
            try
            {
                version = await MonitorCompanion.VersionAsync(adb, Token);
                status = version.Protocol == 1 ? "正常" : $"协议 {version.Protocol} 与电脑端不兼容";
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { status = ex.Message; }
            ControlRow("组件通信", Label(status));
            if (version != null) ControlRow("组件版本", Label(DescribeVersion(version)));
            try
            {
                var health = await MonitorCompanion.HealthAsync(adb, Token);
                ControlRow("保活状态", Label(health.Describe()));
                // 待机把包停掉之后，电视端自己起不来；能连上就说明 ADB 还在，直接把界面拉起来。
                if (!health.Ok) ToolsList.Children.Add(ActionButton("在电视上打开组件界面", OpenCompanionAsync));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { ControlRow("保活状态", Label(ex.Message)); }
        }
        string installLabel = !installed ? "安装电视端组件"
            : version is { Outdated: true } ? $"更新组件到 {MonitorCompanion.Bundled.Name}"
            : "更新或重新安装组件";
        ToolsList.Children.Add(ActionButton(installLabel, () => ChangeCompanionAsync(install: true)));
        if (installed) ToolsList.Children.Add(ActionButton("卸载电视端组件", () => ChangeCompanionAsync(install: false)));

        // 画质读取工具和上面的常驻组件是两件事：一个是保活看门狗，一个是读写面板原生寄存器。
        // 用户只在这一页管电视上的东西，所以两件的状态和按钮放在同一张卡里。
        bool? deployed = await MonitorTool.DeployedAsync(adb, Token);
        ControlRow("画质读取工具", Label(deployed switch { true => "已部署", false => "未部署", _ => "检测失败" }));
        ToolsList.Children.Add(Label("面板底层的原生参数（背光、色彩空间、320Hz、FreeSync 等）由一个小工具读取，首次使用自动部署；电视恢复出厂会清空缓存，需要重新部署。"));
        ToolsList.Children.Add(ActionButton("重新部署画质读取工具", RedeployToolAsync));

        Notice.Text = expectedInstalled switch
        {
            true when installed => "已安装，电视已确认。",
            false when !installed => "已卸载，电视已确认。",
            true => "安装命令已结束，电视仍报告组件未安装。",
            false => "卸载命令已结束，电视仍报告组件已安装。",
            null => $"已检测 · {wirelessModel ?? adb.Device}"
        };
    }

    private async Task RedeployToolAsync()
    {
        Notice.Text = "正在重新部署画质读取工具…";
        try
        {
            await MonitorTool.RedeployAsync(adb, Token);
            Notice.Text = "画质读取工具已重新部署。";
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Notice.Text = "部署失败：" + ex.Message;
        }
        if (Token.IsCancellationRequested) return;
        ToolsList.Children.Clear();
        await RenderCompanionPageAsync();
    }

    private async Task ChangeCompanionAsync(bool install)
    {
        if (!install && !await ConfirmActionAsync("卸载电视端组件？",
            $"将从 {wirelessModel}（{adb.Device}）移除「Lights Out 显示器控制」及其应用数据。", "卸载")) return;
        Notice.Text = install ? "正在安装电视端组件…" : "正在卸载电视端组件…";
        bool? expected = null;
        try
        {
            if (install)
            {
                await adb.InstallPackageAsync(MonitorCompanion.Package, Token);
                // 装完还要授权、加白名单、绑无障碍，否则重启后没人能把 ADB 打开。
                await MonitorCompanion.ConfigureAsync(adb, Token);
            }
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
