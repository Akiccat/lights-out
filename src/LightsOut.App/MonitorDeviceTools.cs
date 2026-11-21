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
        string volume;
        try { volume = await adb.ShellAsync(["cmd","media_session","volume","--stream","3","--get"], Token); }
        catch (IOException) { volume = ""; }
        var range = Regex.Match(volume, @"(?i)volume is (\d+) in range \[(\d+)\.\.(\d+)\]");
        if (range.Success && int.TryParse(range.Groups[1].Value, out var level) &&
            int.TryParse(range.Groups[2].Value, out var min) && int.TryParse(range.Groups[3].Value, out var max) && max > min && level >= min && level <= max)
            Range("媒体音量", min, max, level, async v =>
            {
                await adb.ShellAsync(["cmd","media_session","volume","--stream","3","--set",v.ToString()], Token);
                await RenderAsync();
            });
        ToolsList.Children.Add(ActionButton("选择声音输出设备", () =>
            NavigateAsync(["声音","音频","声音设置"], ["声音输出","音频输出","输出设备","声音输出设备"])));
        MenuButtons();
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

    private async Task<UiScale> ScaleAsync()
    {
        async Task<string> Read(string key, string pattern)
        {
            var result = await adb.ShellAsync(["wm", key], Token);
            if (!Regex.IsMatch(result, "^Physical " + key + ": " + pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
                throw new IOException("设备没有返回有效的 " + key + "。");
            var match = Regex.Match(result, "^Override " + key + ": (" + pattern + ")", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : "reset";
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
        if (await ScaleAsync() != value) throw new IOException("显示器未确认界面尺寸。可点「恢复原尺寸」重试。");
    }

    private async Task DeviceToolsAsync()
    {
        Heading("显示器系统界面");
        var originalPath = await DeviceFileAsync("ui-scale");
        if (File.Exists(originalPath))
            ToolsList.Children.Add(ActionButton("恢复原尺寸", async () =>
            {
                await WriteScaleAsync(JsonFiles.Read<UiScale>(originalPath));
                File.Delete(originalPath); await RenderAsync(); Notice.Text = "已恢复进入 4K 前的界面尺寸。";
            }));
        else ConfirmButton("启用 4K 界面", "将显示器内置 Android 界面设为 3840 × 2160、640 DPI。原尺寸会保存在本机。", async () =>
        {
            var before = await ScaleAsync();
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
        MenuButtons();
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

    private async Task AddPicturePresetsAsync(Dictionary<string,int> values)
    {
        if (values.Count == 0) return;
        var file = await DeviceFileAsync("picture-presets");
        var saved = File.Exists(file) ? JsonFiles.Read<Dictionary<string,Dictionary<string,int>>>(file) : [];
        var editor = new Expander { Header = "手动画质预设", HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var container = new StackPanel { Spacing = 6 };
        container.Children.Add(Label("保存本页可直接调节的画质参数。"));
        var name = new TextBox { PlaceholderText = "新预设名称", MaxLength = 50 };
        container.Children.Add(name);
        container.Children.Add(ActionButton("保存当前值", async () =>
        {
            var title = name.Text.Trim();
            if (title.Length == 0 || saved.ContainsKey(title)) throw new ArgumentException("请输入新的预设名称。");
            var current = await PictureSettings.ReadAsync(adb, PictureSettings.Picture, Token);
            var valid = PictureSettings.Picture.Where(f => current.TryGetValue(f.Key, out var v) && f.Accepts(v)).ToDictionary(f => f.Key, f => current[f.Key]);
            if (valid.Count == 0) throw new IOException("没有可保存的画质参数。");
            saved.Add(title, valid); JsonFiles.Write(file, saved); await RenderAsync(); Notice.Text = "已保存「" + title + "」。";
        }));
        if (saved.Count > 0)
        {
            var list = new ComboBox { ItemsSource = saved.Keys.ToArray(), PlaceholderText = "选择已保存的预设", HorizontalAlignment = HorizontalAlignment.Stretch };
            container.Children.Add(list);
            container.Children.Add(ActionButton("应用所选画质", async () =>
            {
                if (list.SelectedItem is not string title) throw new ArgumentException("请先选择预设。");
                var fields = PictureSettings.Picture.Where(f => saved[title].TryGetValue(f.Key, out var v) && f.Accepts(v)).ToArray();
                var previous = await PictureSettings.ReadAsync(adb, fields, Token);
                if (fields.Length == 0 || fields.Any(f => !previous.TryGetValue(f.Key, out var v) || !f.Accepts(v)))
                    throw new IOException("当前模式无法完整读取该预设的参数。");
                var backup = await DeviceFileAsync("before-preset");
                var originals = File.Exists(backup) ? JsonFiles.Read<Dictionary<string,int>>(backup) : [];
                foreach (var (key, value) in previous) originals.TryAdd(key, value);
                JsonFiles.Write(backup, originals);
                try { await ApplyValuesAsync(fields, saved[title]); }
                finally { if (!lifetime.IsCancellationRequested) await RenderAsync(); }
                Notice.Text = "已应用并回读「" + title + "」。";
            }));
            var delete = ActionButton("删除所选预设", async () =>
            {
                if (list.SelectedItem is not string title) throw new ArgumentException("请先选择预设。");
                saved.Remove(title); JsonFiles.Write(file, saved); await RenderAsync(); Notice.Text = $"已删除「{title}」。";
            });
            container.Children.Add(delete);
        }
        var baseline = await DeviceFileAsync("before-preset");
        if (File.Exists(baseline)) container.Children.Add(ActionButton("恢复应用预设前的画质", async () =>
        {
            var before = JsonFiles.Read<Dictionary<string,int>>(baseline);
            await ApplyValuesAsync(PictureSettings.Picture.Where(f => before.ContainsKey(f.Key)), before);
            File.Delete(baseline); await RenderAsync(); Notice.Text = "已恢复预设前的画质。";
        }));
        editor.Content = container; ToolsList.Children.Add(editor);
    }

    private async Task ApplyValuesAsync(IEnumerable<PictureControl> fields, Dictionary<string,int> values)
    {
        foreach (var field in fields)
        {
            if (await PictureSettings.WriteAsync(adb, field, values[field.Key], Token) != values[field.Key])
                throw new IOException($"显示器没有确认「{field.Label}」。可在手动画质预设中恢复原值。");
            if (field.Key == "picture_mode") await Task.Delay(800, Token);
        }
    }
}
