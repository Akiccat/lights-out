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
    private static readonly (int Id, string Label)[] Sources = [(23,"HDMI 1"),(24,"HDMI 2"),(29,"DisplayPort"),(30,"USB-C")];

    private async Task<string> DeviceFileAsync(string name)
    {
        if (adb.Device == null)
        {
            var id = display?.DeviceId ?? throw new IOException("请先在连接设置中选择显示器。");
            var wiredKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("DDC/" + id)));
            return Path.Combine(ProductPaths.Root, "local", "monitor", "devices", wiredKey, name + ".json");
        }
        if (deviceKey == null)
        {
            var serial = await adb.ShellAsync(["getprop", "ro.serialno"], Token);
            var model = await adb.ShellAsync(["getprop", "ro.product.model"], Token);
            var id = string.IsNullOrWhiteSpace(serial) || serial.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? adb.Device : serial;
            deviceKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{id}")));
        }
        return Path.Combine(ProductPaths.Root, "local", "monitor", "devices", deviceKey, name + ".json");
    }

    private async Task SourcesAsync()
    {
        var source = await adb.ShellAsync(["settings", "get", "global", "mitv.tvplayer.hdmi.last.source"], Token);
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
        }))), 2);
        Heading("声音");
        Buttons([("音量 −", () => KeyAsync("VOLUME_DOWN")), ("静音", () => KeyAsync("VOLUME_MUTE")), ("音量 +", () => KeyAsync("VOLUME_UP"))]);
        if (await ReadVolumeAsync() is { } volume)
            Range("媒体音量", volume.Min, volume.Max, volume.Value, async v =>
            {
                int actual = await WriteVolumeAsync(v);
                await RenderAsync();
                Notice.Text = $"媒体音量 · {actual}";
            });
    }

    private async Task<(int Min, int Value, int Max)?> ReadVolumeAsync()
    {
        string output;
        try { output = await adb.ShellAsync(["cmd","media_session","volume","--stream","3","--get"], Token); }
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

    private void ConfirmButton(string label, string explanation, Func<Task> action)
    {
        var button = new Button { Content = label };
        var flyout = new Flyout();
        var content = new StackPanel { MaxWidth = 280, Spacing = 8 };
        content.Children.Add(Label(explanation));
        content.Children.Add(ActionButton("确认" + label, async () => { flyout.Hide(); await action(); }));
        flyout.Content = content; button.Flyout = flyout;
        ToolsList.Children.Add(button);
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
            var result = await adb.ShellAsync(["wm", key], Token);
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
        if (File.Exists(originalPath))
            ToolsList.Children.Add(ActionButton("恢复原尺寸", async () =>
            {
                await WriteScaleAsync(JsonFiles.Read<UiScale>(originalPath));
                File.Delete(originalPath); await RenderAsync(); Notice.Text = "已恢复进入 4K 前的界面尺寸。";
            }));
        else ConfirmButton("启用 4K 界面", "将显示器内置 Android 界面设为 3840 × 2160、640 DPI。原尺寸会保存在本机。", async () =>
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
        });
        ToolsList.Children.Add(ActionButton("打开显示器系统设置", async () =>
        {
            await adb.ShellAsync(["am","start","-a","android.settings.SETTINGS"], Token);
            await Task.Delay(350, Token); await ShowMenuAsync();
        }));
        try { await PanelInformationAsync(); }
        catch (Exception ex) when (ex is IOException or TimeoutException) { Notice.Text = ex.Message; }
        Heading("维护");
        ToolsList.Children.Add(ActionButton("选择 APK 并安装", async () =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(owner) { CommitButtonText = "安装到显示器" };
            picker.FileTypeFilter.Add(".apk");
            var file = await picker.PickSingleFileAsync();
            if (file == null || lifetime.IsCancellationRequested) return;
            await adb.InstallPackageAsync(file.Path, Token);
            Notice.Text = $"显示器已确认安装 {Path.GetFileName(file.Path)}。";
        }));
        ToolsList.Children.Add(ActionButton("导出本次操作记录", async () =>
        {
            var directory = Directory.CreateDirectory(Path.Combine(ProductPaths.Root, "local", "monitor", "logs")).FullName;
            var path = Path.Combine(directory, $"monitor-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            await File.WriteAllLinesAsync(path, history.Prepend($"显示器 {adb.Device}"), Token);
            Notice.Text = "记录已保存到 " + path;
        }));
    }

    private async Task PanelInformationAsync()
    {
        var model = await adb.ShellAsync(["getprop", "ro.boot.model_name"], Token);
        if (model.Length > 0)
        {
            // Select the booted hardware profile from the vendor table shared across several models.
            string profiles;
            try { profiles = await adb.ShellAsync(["cat", "/vendor/config/model_sum.ini"], Token); }
            catch (IOException) { profiles = ""; }
            foreach (var section in Regex.Split(profiles, @"(?m)^\s*\[[^\r\n\]]+\]\s*$"))
            {
                string Field(string key) => Regex.Match(section, $@"(?m)^{key}[ \t]*=[ \t]*([^\r\n;#]+)").Groups[1].Value.Trim();
                if (!string.Equals(Field("MODEL_NAME"), model, StringComparison.Ordinal)) continue;
                var vendor = Field("PANEL_VENDOR");
                if (vendor.Equals("BOE", StringComparison.OrdinalIgnoreCase)) vendor = "京东方（BOE）";
                var size = Field("PANEL_SIZE");
                var detail = string.Join(" · ", new[] { vendor, size.Length == 0 ? "" : size + " 英寸", Field("PANEL_TYPE") }
                    .Where(s => s.Length > 0));
                if (detail.Length > 0) ControlRow("面板配置", Label(detail));
                ControlRow("固件配置型号", Label(model));
                break;
            }
        }
        const string package = "mediatek.factorymenu.ui";
        const string action = "mediatek.tvsetting.factory.intent.action.FactorymenuActivity";
        string entry;
        try { entry = await adb.ShellAsync(["cmd", "package", "resolve-activity", "-a", action, "-p", package], Token); }
        catch (IOException) { return; }
        if (!entry.Contains("packageName=" + package, StringComparison.Ordinal) ||
            !entry.Contains("enabled=true exported=true", StringComparison.Ordinal)) return;
        ToolsList.Children.Add(ActionButton("打开工厂菜单", async () =>
        {
            var result = await adb.ShellAsync(["am", "start", "-W", "-a", action, "-p", package], Token);
            if (!result.Split('\n', StringSplitOptions.TrimEntries).Contains("Status: ok"))
                throw new IOException("显示器未确认打开工厂菜单。");
            Notice.Text = "工厂菜单已在显示器上打开。";
        }));
    }
}
