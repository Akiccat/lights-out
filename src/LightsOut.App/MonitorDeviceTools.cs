using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LightsOut.App.MonitorTools;
using LightsOut.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    private string? deviceKey;
    private static readonly (int Id, string Label)[] Sources = [(23,"HDMI 1"),(24,"HDMI 2"),(29,"DP"),(30,"USBC")];

    private async Task<string> DeviceFileAsync(string name)
    {
        if (!Connected) throw new IOException("请先连接显示器。");
        if (deviceKey == null)
        {
            var serial = await ReadForPageAsync(ct => adb.ShellAsync(["getprop", "ro.serialno"], ct));
            var model = await ReadForPageAsync(ct => adb.ShellAsync(["getprop", "ro.product.model"], ct));
            var id = string.IsNullOrWhiteSpace(serial) || serial.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? adb.Device : serial;
            deviceKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{id}")));
            MonitorIdentity.PruneDeviceFolders(deviceKey);
        }
        return Path.Combine(ProductPaths.Root, "local", "monitor", "devices", deviceKey, name + ".json");
    }

    private async Task SourcesAsync()
    {
        var source = await ReadForPageAsync(ct => adb.ShellAsync(["settings", "get", "global", "mitv.tvplayer.hdmi.last.source"], ct));
        Heading(int.TryParse(source, out var input) && Sources.Any(s => s.Id == input)
            ? "信号源 · " + Sources.First(s => s.Id == input).Label : "信号源");
        Buttons(Sources.Select(s => (s.Label, (Func<Task>)(async () =>
        {
            var reply = await adb.ShellAsync(["am","start","-a","com.xiaomi.mitv.tvplayer.EXTSRC_PLAY","-n",
                "com.xiaomi.mitv.tvplayer/.ExternalSourceActivity","--ei","input",s.Id.ToString()], Token);
            if (reply.Contains("Error", StringComparison.OrdinalIgnoreCase)) throw new IOException(reply);
            await Task.Delay(450, Token);
            await RenderAsync();
            var reported = await adb.ShellAsync(["settings","get","global","mitv.tvplayer.hdmi.last.source"], Token);
            Notice.Text = reported == s.Id.ToString() ? $"显示器报告当前输入为 {s.Label}。" : $"已请求切换至 {s.Label}，显示器尚未确认。";
        }))), 4);
        await SoundOutputAsync();
        Heading("音量");
        Buttons([("音量 −", () => KeyAsync("VOLUME_DOWN")), ("静音", () => KeyAsync("VOLUME_MUTE")), ("音量 +", () => KeyAsync("VOLUME_UP"))]);
        if (await ReadVolumeAsync() is { } volume)
            Range("媒体音量", volume.Min, volume.Max, volume.Value, async v =>
            {
                int actual = await WriteVolumeAsync(v);
                await RenderAsync();
                Notice.Text = $"媒体音量 · {actual}";
            });
    }

    private async Task SoundOutputAsync()
    {
        SoundOutput? output;
        try { output = await ReadForPageAsync(ct => MonitorSound.ReadAsync(adb, ct)); }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            Heading("声音输出");
            ToolsList.Children.Add(Label(ex.Message));
            return;
        }
        if (output is null)
        {
            Heading("声音输出");
            ToolsList.Children.Add(Label("这台电视没有返回当前声音输出。"));
            return;
        }

        Heading("声音输出 · " + MonitorSound.Label(output.Device));
        int current = output.Device;
        Buttons(MonitorSound.Outputs.Select(item => (item.Id == current || (current == 3 && item.Id == 8) ? "✓ " + item.Label : item.Label,
            (Func<Task>)(async () =>
            {
                await MonitorSound.SetAsync(adb, item.Id, Token);
                await RenderAsync();
                Notice.Text = $"声音输出 · {MonitorSound.Label(item.Id)}";
            }))), 3);
        var details = new List<string>();
        if (output.HdmiSystemAudio) details.Add("HDMI 系统音频已开");
        if (!output.Spdif) details.Add("未检测到光纤输出");
        if (details.Count > 0) ToolsList.Children.Add(Hint(string.Join("　", details)));
    }

    private async Task<(int Min, int Value, int Max)?> ReadVolumeAsync()
    {
        string output;
        try { output = await ReadForPageAsync(ct => adb.ShellAsync(["cmd","media_session","volume","--stream","3","--get"], ct)); }
        catch (IOException) { return null; }
        var range = Regex.Match(output, @"(?i)volume is (\d+) in range \[(\d+)\.\.(\d+)\]");
        if (range.Success && int.TryParse(range.Groups[1].Value, out var level) &&
            int.TryParse(range.Groups[2].Value, out var min) && int.TryParse(range.Groups[3].Value, out var max)
            && max > min && level >= min && level <= max) return (min, level, max);
        return null;
    }

    private async Task<int> WriteVolumeAsync(int level)
    {
        var current = await ReadVolumeAsync();
        if (current is not { } v || level < v.Min || level > v.Max) throw new IOException("媒体音量超出设备当前范围。");
        if (level != v.Value) await adb.ShellAsync(["cmd","media_session","volume","--stream","3","--set",level.ToString()], Token);
        return (await ReadVolumeAsync())?.Value ?? throw new IOException("显示器未回读媒体音量。");
    }

    /// <summary>Turns the guardian's status line into words.</summary>
    private static string DescribeGuardian(string status)
    {
        int at = status.IndexOf("last=", StringComparison.Ordinal);
        string last = at < 0 ? status : status[(at + 5)..];
        string current = at < 0 ? status : status[..at];
        string running = current.Contains("adbd=up", StringComparison.Ordinal) ? "无线 ADB 正在运行"
            : current.Contains("adbd=down", StringComparison.Ordinal) ? "无线 ADB 未运行"
            : "状态未知";
        string streak = "";
        int failAt = status.IndexOf("fail=", StringComparison.Ordinal);
        if (failAt >= 0)
        {
            int end = status.IndexOf(' ', failAt);
            string value = end < 0 ? status[(failAt + 5)..] : status[(failAt + 5)..end];
            if (int.TryParse(value, out int failures) && failures > 0)
            {
                string since = "";
                int sinceAt = status.IndexOf("since=", StringComparison.Ordinal);
                if (sinceAt >= 0)
                {
                    int sinceEnd = status.IndexOf(' ', sinceAt);
                    since = "，已持续 " + (sinceEnd < 0 ? status[(sinceAt + 6)..] : status[(sinceAt + 6)..sinceEnd]);
                }
                streak = " · 连续失败 " + failures + " 次" + since;
            }
        }
        string described =
            last == "never" ? "还没执行过"
            : last == "adbd=up" ? "最近一次检查正常"
            : last == "offline" ? "显示器未联网，本轮已跳过"
            : last.StartsWith("probe=", StringComparison.Ordinal) ? "最近一次自检 " + (last[6..] == "ok" ? "通过" : last[6..])
            : last.Contains("adbd=up", StringComparison.Ordinal) ? "上次恢复成功"
            : last.Contains("switches=ok", StringComparison.Ordinal) ? "开关已写入，但 ADB 仍未启动"
            : "上次恢复未生效（" + last.Replace("switches=", "开关 ").Replace("tvservice=", "电视服务 ") + "）";
        return at < 0 ? described : running + streak + " · " + described;
    }

    /// <summary>
    /// 把组件记的开机广播与自愈次数翻成人话。
    ///
    /// 这一栏是判断保活有没有真生效的关键证据：包一旦被 force-stop 就收不到隐式广播，
    /// 所以“收到开机广播 N 次”比“服务现在活着”更能说明问题。
    /// </summary>
    private static string DescribeEvents(string status)
    {
        string? boot = Field(status, "boot=");
        string? restore = Field(status, "restore=");
        if (boot is null && restore is null) return "暂无记录（组件 1.22 起才有）";
        List<string> parts = [];
        if (boot is not null)
        {
            int slash = boot.IndexOf('/');
            string age = slash > 0 ? boot[..slash] : boot;
            string rest = slash > 0 ? boot[(slash + 1)..] : "";
            int hash = rest.LastIndexOf('#');
            string action = hash > 0 ? rest[..hash] : rest;
            string count = hash > 0 ? rest[(hash + 1)..] : "?";
            parts.Add($"开机广播 {count} 次，最近一次 {age} 前" + (action.Length > 0 ? $"（{action}）" : ""));
        }
        if (restore is not null)
        {
            int hash = restore.LastIndexOf('#');
            string age = hash > 0 ? restore[..hash] : restore;
            string count = hash > 0 ? restore[(hash + 1)..] : "?";
            parts.Add($"自动恢复无线 ADB {count} 次，最近一次 {age} 前");
        }
        return string.Join("；", parts);
    }

    private static string? Field(string text, string key)
    {
        int at = text.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return null;
        int start = at + key.Length;
        int end = text.IndexOf(' ', start);
        return end < 0 ? text[start..] : text[start..end];
    }

    private Button ConfirmButton(string label, string explanation, Func<Task> action)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        var flyout = new Flyout();
        var content = new StackPanel { MaxWidth = 280, Spacing = 8 };
        content.Children.Add(Label(explanation));
        content.Children.Add(ActionButton("确认" + label, async () => { flyout.Hide(); await action(); }));
        flyout.Content = content; button.Flyout = flyout;
        return button;
    }

    private sealed record UiScale(string Size, string Density);
    private sealed record WindowMetric(string Physical, string? Override)
    {
        public string Effective => Override ?? Physical;
        public bool Matches(string requested) => requested == "reset" ? Override == null : Effective == requested;
    }
    private sealed record ScaleReading(WindowMetric Size, WindowMetric Density)
    {
        public UiScale Overrides => new(Size.Override ?? "reset", Density.Override ?? "reset");
    }

    private async Task<ScaleReading> ScaleAsync()
    {
        async Task<WindowMetric> Read(string key, string pattern)
        {
            var result = await ReadForPageAsync(ct => adb.ShellAsync(["wm", key], ct));
            const RegexOptions options = RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            string? Value(string kind)
            {
                var match = Regex.Match(result, $@"^{kind} {key}:[ \t]*({pattern})[ \t]*\r?$", options);
                return match.Success ? match.Groups[1].Value : null;
            }
            var physical = Value("Physical") ?? throw new IOException("设备未返回有效的系统界面尺寸或密度。");
            return new(physical, Value("Override"));
        }
        return new(await Read("size", @"\d+x\d+"), await Read("density", @"\d+"));
    }

    private async Task WriteScaleAsync(UiScale value)
    {
        if (!(value.Size == "reset" || Regex.IsMatch(value.Size, @"^\d{1,5}x\d{1,5}$")) ||
            !(value.Density == "reset" || Regex.IsMatch(value.Density, @"^\d{1,4}$")))
            throw new InvalidDataException("保存的界面尺寸无效。");
        await adb.ShellAsync(["wm","size",value.Size], Token);
        await adb.ShellAsync(["wm","density",value.Density], Token);
        var reading = await ScaleAsync();
        if (!reading.Size.Matches(value.Size) || !reading.Density.Matches(value.Density))
            throw new IOException("显示器未确认界面尺寸。可点「恢复原尺寸」重试。");
    }

    private async Task DeviceToolsAsync()
    {
        Heading("显示器系统界面");
        try
        {
            var reading = await ScaleAsync();
            ControlRow("当前界面尺寸", Label($"{reading.Size.Effective.Replace("x", " × ")} 像素 · {reading.Density.Effective} DPI"));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            ControlRow("当前界面尺寸", Label("读取失败，可点「刷新」重试。"));
        }
        var originalPath = await DeviceFileAsync("ui-scale");
        var systemActions = ActionRow();
        ToolsList.Children.Add(systemActions);
        if (File.Exists(originalPath))
            systemActions.Children.Add(ActionButton("恢复原尺寸", async () =>
            {
                await WriteScaleAsync(JsonFiles.Read<UiScale>(originalPath));
                File.Delete(originalPath); await RenderAsync(); Notice.Text = "已恢复进入 4K 前的界面尺寸。";
            }));
        else systemActions.Children.Add(ConfirmButton("启用 4K 界面", "将显示器内置 Android 界面设为 3840 × 2160、640 DPI。原尺寸会保存在本机。", async () =>
        {
            var before = (await ScaleAsync()).Overrides;
            JsonFiles.Write(originalPath, before);
            try { await WriteScaleAsync(new("3840x2160","640")); }
            catch
            {
                try { await WriteScaleAsync(before); File.Delete(originalPath); }
                finally { await RenderAsync(); }
                throw;
            }
            await RenderAsync(); Notice.Text = "设备已回读 4K 界面参数。";
        }));
        systemActions.Children.Add(ActionButton("打开显示器系统设置", async () =>
        {
            await adb.ShellAsync(["am","start","-a","android.settings.SETTINGS"], Token);
            await Task.Delay(350, Token); await ShowMenuAsync();
        }));
        try { await AddDeviceMenuAsync(systemActions, "mediatek.factorymenu.ui", "mediatek.tvsetting.factory.intent.action.FactorymenuActivity", "工厂菜单"); }
        catch (Exception ex) when (ex is IOException or TimeoutException) { Notice.Text = ex.Message; }
        Heading("ADB 保活");
        ToolsList.Children.Add(Hint("开启后，显示器重启或恢复供电时会自动打开无线调试。"));
        try
        {
            var report = await ReadForPageAsync(ct => MonitorCompanion.GuardianAsync(adb, false, ct));
            var toggle = new ToggleSwitch
            {
                IsOn = report.Config.Enabled, OnContent = "已开启", OffContent = "已关闭",
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 0
            };
            toggle.Toggled += async (_, _) => await WorkAsync(async () =>
            {
                var updated = await MonitorCompanion.SetGuardianAsync(adb, toggle.IsOn ? "enabled=1" : "enabled=0", Token);
                Notice.Text = updated.Enabled ? "已开启，检测链路恢复。" : "已关闭，显示器不会再被自动唤醒。";
            });
            ControlRow("保活", toggle);

            var interval = new NumberBox
            {
                Value = report.Config.Interval, Minimum = 30, Maximum = 3600, SmallChange = 30,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                VerticalAlignment = VerticalAlignment.Center
            };
            var saveInterval = ActionButton("保存间隔", async () =>
            {
                double value = interval.Value;
                if (double.IsNaN(value) || value < 30 || value > 3600) throw new IOException("检测间隔需要在 30 到 3600 秒之间。");
                var updated = await MonitorCompanion.SetGuardianAsync(adb, "interval=" + (int)Math.Round(value), Token);
                Notice.Text = $"检测间隔已设为 {updated.Interval} 秒，显示器已确认。";
            });
            var intervalRow = new Grid { ColumnSpacing = 10, MaxWidth = 328, HorizontalAlignment = HorizontalAlignment.Right };
            intervalRow.ColumnDefinitions.Add(new ColumnDefinition());
            intervalRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            intervalRow.Children.Add(interval);
            Grid.SetColumn(saveInterval, 1);
            intervalRow.Children.Add(saveInterval);
            ControlRow("检测间隔（秒）", intervalRow);
            ToolsList.Children.Add(Hint("间隔越短，恢复越快，唤醒也越频繁。实际间隔可能受系统调度影响。"));
            ControlRow("当前状态", Label(DescribeGuardian(report.Status)));
            ControlRow("开机与自愈", Label(DescribeEvents(report.Status)));
            var health = await ReadForPageAsync(ct => MonitorCompanion.HealthAsync(adb, ct));
            ControlRow("恢复能力", Label(health.Describe()));
            if (!health.Ok)
                ToolsList.Children.Add(ActionButton("修复保活（授权 / 白名单 / 无障碍）", async () =>
                {
                    var fixedHealth = await MonitorCompanion.ConfigureAsync(adb, Token);
                    Notice.Text = "保活已修复：" + fixedHealth.Describe();
                    await RenderAsync();
                }));
            if (report.Passes.Length > 0)
                ToolsList.Children.Add(Hint("最近检查\n" + string.Join("\n", report.Passes.Reverse().Take(3))));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or FileNotFoundException)
        {
            ControlRow("当前状态", Label(ex.Message));
            ToolsList.Children.Add(ActionButton("管理电视端组件", () => NavigateAsync(MonitorSection.Connection)));
        }
        ToolsList.Children.Add(ActionRow(ConfirmButton("立即恢复无线 ADB", "先检查无线 ADB。如果端口未就绪且已联网，会尝试恢复。恢复期间连接可能短暂中断。", async () =>
        {
            var report = await MonitorCompanion.GuardianAsync(adb, true, Token);
            if (report.Status == "busy")
            {
                Notice.Text = "电视端正在处理其他操作，请稍后再试。";
                return;
            }
            Notice.Text = "已完成检查 · " + DescribeGuardian(report.Status);
        })));
        Heading("安装与记录");
        var install = ActionButton("选择 APK 并安装", async () =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(owner) { CommitButtonText = "安装到显示器" };
            picker.FileTypeFilter.Add(".apk");
            var file = await picker.PickSingleFileAsync();
            if (file == null || lifetime.IsCancellationRequested) return;
            await adb.InstallPackageAsync(file.Path, Token);
            Notice.Text = $"显示器已确认安装 {Path.GetFileName(file.Path)}。";
        });
        var export = ActionButton("导出本次操作记录", async () =>
        {
            var directory = Directory.CreateDirectory(Path.Combine(ProductPaths.Root, "local", "monitor", "logs")).FullName;
            var path = Path.Combine(directory, $"monitor-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            await File.WriteAllLinesAsync(path, history.Prepend($"显示器 {adb.Device}"), Token);
            Notice.Text = "记录已保存到 " + path;
        });
        ToolsList.Children.Add(ActionRow(install, export));
    }

    private async Task AddDeviceMenuAsync(StackPanel actions, string package, string action, string label)
    {
        string entry;
        try { entry = await ReadForPageAsync(ct => adb.ShellAsync(["cmd", "package", "resolve-activity", "-a", action, "-p", package], ct)); }
        catch (IOException) { return; }
        if (!entry.Contains("packageName=" + package, StringComparison.Ordinal) ||
            !entry.Contains("enabled=true exported=true", StringComparison.Ordinal)) return;
        actions.Children.Add(ActionButton("打开" + label, async () =>
        {
            var result = await adb.ShellAsync(["am", "start", "-W", "-a", action, "-p", package], Token);
            if (!result.Split('\n', StringSplitOptions.TrimEntries).Contains("Status: ok"))
                throw new IOException($"显示器未确认打开{label}。");
            Notice.Text = $"{label}已在显示器上打开。";
        }));
    }
}
