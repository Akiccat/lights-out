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
    private MonitorIdentity? identity;
    private long lastRecovery;
    /// <summary>两次按身份搜索之间的最小间隔；重连失败时不要每 30 秒扫一次全网。</summary>
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(45);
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
        identity = MonitorIdentity.Load();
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
        if (working || modeCheck != null || connectionCheck != null || lifetime.IsCancellationRequested) return;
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
            await RequestPageAsync();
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
                return;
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
        }

        // 连不上之后不要死认那个地址：这台显示器重启会换 IP，Wi-Fi MAC 也会随机化，只有序列号不变。
        // 所以按身份在局域网里重新找一遍，找到了就接着用，找不到才退回“等待恢复”。
        if (await TryRecoverAsync(token))
        {
            ShowDevice();
            return;
        }
        if (!hadWireless)
        {
            connectionTimer.Interval = TimeSpan.FromSeconds(Math.Min(300, connectionTimer.Interval.TotalSeconds * 2));
            return;
        }
        if (monitoredAddress == null) connectionTimer.Stop();
        deviceKey = null;
        selectedPreset = null;
        connectionChanged = true;
        ShowDevice();
    }

    /// <summary>
    /// 按记录的身份把显示器找回来。优先用 SSDP 的 UUID（里面就是序列号，连 ADB 还没开也能认），
    /// 其次才靠 5555 端口扫描 + ADB 握手，连上后再核对一次序列号，避免连到旁边别的设备。
    /// </summary>
    private async Task<bool> TryRecoverAsync(CancellationToken token)
    {
        if (monitoredAddress == null && identity == null) return false;
        long now = Environment.TickCount64;
        if (now - lastRecovery < (long)RecoveryInterval.TotalMilliseconds) return false;
        lastRecovery = now;

        NetworkDisplay[] found;
        try { found = await MonitorDiscovery.FindAsync(MonitorAdb.Installed ? adb : null, token); }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException
            or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException) { return false; }
        if (token.IsCancellationRequested) return false;

        string? serial = identity?.Serial;
        var candidates = serial is { Length: > 0 } known
            ? found.Where(d => d.MatchesSerial(known)).ToArray()
            : [];
        // 认不出身份时不要乱连别人的设备：只有全网恰好一台才当作是它。
        if (candidates.Length == 0 && found.Length == 1) candidates = found;
        foreach (var candidate in candidates)
        {
            try
            {
                wirelessModel = await adb.ConnectAsync(candidate.Endpoint, token, waitForAuthorization: false);
                if (serial is { Length: > 0 } && !identity!.Matches(adb))
                {
                    await adb.DisconnectAsync(candidate.Endpoint, token);
                    continue;
                }
                identity = new MonitorIdentity(adb.Serial ?? serial ?? "", adb.Device ?? candidate.Endpoint, wirelessModel ?? "");
                MonitorIdentity.Save(identity);
                monitoredAddress = adb.Device;
                connectionTimer.Interval = HeartbeatInterval;
                connectionChanged = true;
                Notice.Text = "显示器地址变了，已按序列号重新连上 " + candidate.Name + "。";
                return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception
                or System.Net.Sockets.SocketException or InvalidOperationException or UnauthorizedAccessException) { continue; }
        }
        return false;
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
        // 这三处都会整页重建，必须走渲染闸门，否则会和正在进行的渲染交错出两份控件。
        await EnqueueRenderAsync(() => { ToolsList.Children.Clear(); return RenderCompanionPageAsync(); });
    }

    /// <summary>版本栏文字：装的是哪一版，比随包的旧还是新。</summary>
    private static string DescribeVersion(MonitorCompanion.CompanionVersion version) =>
        version.Code == 0 ? "未知（组件较旧，建议更新）"
        : version.Outdated ? $"{version.Describe} · 可更新到 {MonitorCompanion.Bundled.Name}"
        : version.Code > MonitorCompanion.Bundled.Code ? $"{version.Describe} · 比电脑端新"
        : $"{version.Describe} · 最新";

    private async Task RenderCompanionPageAsync(bool? expectedInstalled = null)
    {
        if (LoadingRows.Children.Count == 0) ShowPlaceholders();
        bool installed;
        try { installed = await ReadForPageAsync(ct => MonitorCompanion.InstalledAsync(adb, ct)); }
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
                version = await ReadForPageAsync(ct => MonitorCompanion.VersionAsync(adb, ct));
                status = version.Protocol == 1 ? "正常" : $"协议 {version.Protocol} 与电脑端不兼容";
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { status = ex.Message; }
            ControlRow("组件通信", Label(status));
            if (version != null) ControlRow("组件版本", Label(DescribeVersion(version)));
            else RevealThrough("组件版本");
            try
            {
                var health = await ReadForPageAsync(ct => MonitorCompanion.HealthAsync(adb, ct));
                ControlRow("保活状态", Label(health.Describe()));
                // 待机把包停掉之后，电视端自己起不来；能连上就说明 ADB 还在，直接把界面拉起来。
                if (!health.Ok) ToolsList.Children.Add(ActionButton("在电视上打开组件界面", OpenCompanionAsync));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { ControlRow("保活状态", Label(ex.Message)); }
        }
        else RevealThrough("保活状态");
        // 两样东西合成一步：画质读取工具（读写面板原生寄存器）和保活组件（看门狗）。
        // 分成两个按钮只会让人漏掉其中一个，而漏掉工具就等于还在跑旧代码。
        bool? deployed = await ReadForPageAsync(ct => MonitorTool.DeployedAsync(adb, ct));
        ControlRow("画质读取工具", Label(deployed switch { true => "已部署", false => "未部署", _ => "检测失败" }));
        ToolsList.Children.Add(Hint("显示器恢复出厂设置后，需要重新部署画质读取工具。"));
        string installLabel = !installed ? "部署必要组件"
            : version is { Outdated: true } ? $"更新至 {MonitorCompanion.Bundled.Name}" : "重新部署必要组件";
        var install = ActionButton(installLabel, () => ChangeCompanionAsync(install: true));
        if (!installed || version is { Outdated: true }) install.Style = PrimaryAction;
        ToolsList.Children.Add(installed
            ? ActionRow(install, ActionButton("卸载电视端组件", () => ChangeCompanionAsync(install: false)))
            : ActionRow(install));

        Notice.Text = expectedInstalled switch
        {
            true when installed => "已安装，电视已确认。",
            false when !installed => "已卸载，电视已确认。",
            true => "安装命令已结束，电视仍报告组件未安装。",
            false => "卸载命令已结束，电视仍报告组件已安装。",
            null => ""
        };
    }

    private async Task ChangeCompanionAsync(bool install)
    {
        if (!install && !await ConfirmActionAsync("卸载电视端组件？",
            $"将从 {wirelessModel}（{adb.Device}）移除「Lights Out 显示器控制」及其应用数据。", "卸载")) return;
        Notice.Text = install ? "正在部署必要组件…" : "正在卸载电视端组件…";
        bool? expected = null;
        try
        {
            if (install)
            {
                // 工具先换：面板原生参数只走它这条路，组件装好之后它也得是最新的。先停掉常驻
                // 进程再推，否则旧 jar 还被加载着，推上去的新文件根本不会被执行。
                await MonitorTool.RedeployAsync(adb, Token);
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
                await EnqueueRenderAsync(() => { ToolsList.Children.Clear(); return RenderCompanionPageAsync(expected); });
        }
    }
}
