using LightsOut.App.MonitorTools;
using LightsOut.Core;
using LightsOut.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using PresetValues = System.Collections.Generic.Dictionary<string, int>;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    [Flags]
    private enum Area { Picture = 1, Games = 2, Lamp = 4, Sound = 8, All = 15 }
    private const string WiredBrightness = "ddc_brightness", WiredContrast = "ddc_contrast", Volume = "media_volume";
    private const string Temperature = "picture_color_temperature", Mode = "picture_mode";
    private static readonly PictureControl[] Lamps =
        [MonitorCompanion.Mode, MonitorCompanion.Brightness, MonitorCompanion.Temperature, MonitorCompanion.Color];
    private static readonly (Area Area, string Title)[] PresetGroups =
        [(Area.Picture, "画质"), (Area.Games, "游戏辅助"), (Area.Lamp, "屏幕灯"), (Area.Sound, "媒体音量")];
    private static readonly PictureControl[] WirelessFields = [.. PictureSettings.Picture, .. PictureSettings.ColorGain, .. PictureSettings.Game, .. Lamps];
    private static readonly Dictionary<string, PictureControl> KnownFields = WirelessFields.ToDictionary(f => f.Key);
    private string? selectedPreset;

    private static Area GroupOf(string key)
    {
        if (key == Volume) return Area.Sound;
        if (Lamps.Any(f => f.Key == key)) return Area.Lamp;
        if (PictureSettings.Game.Any(f => f.Key == key)) return Area.Games;
        return Area.Picture;
    }

    private static string Describe(KeyValuePair<string, int> entry)
    {
        if (KnownFields.TryGetValue(entry.Key, out var field))
        {
            if (field.Key == Mode && !field.Accepts(entry.Value)) return $"画面模式 · 固件档位 {entry.Value}";
            return $"{field.Label} {ChoiceLabel(field, entry.Value)}";
        }
        var name = entry.Key switch { WiredBrightness => "亮度", WiredContrast => "对比度", Volume => "媒体音量", _ => entry.Key };
        return $"{name} {entry.Value}";
    }

    private static bool IncludedInMode(string key, PresetValues values)
    {
        if (PictureSettings.ColorGain.Any(f => f.Key == key)) return values.GetValueOrDefault(Temperature, -1) == 3;
        var mode = values.GetValueOrDefault(MonitorCompanion.Mode.Key, -1);
        if (key == MonitorCompanion.Brightness.Key) return mode is 0 or 2;
        if (key == MonitorCompanion.Temperature.Key) return mode == 0;
        if (key == MonitorCompanion.Color.Key) return mode == 2;
        return true;
    }

    private async Task<PresetValues> SnapshotAsync(Area areas)
    {
        var result = new PresetValues();
        if (adb.Device == null)
        {
            if (display == null) return result;
            var ranges = await Task.Run(() => MonitorPicture.Read(display), Token);
            if (ranges.Brightness is { } b) result[WiredBrightness] = checked((int)b.Current);
            if (ranges.Contrast is { } c) result[WiredContrast] = checked((int)c.Current);
            return result;
        }

        var fields = new List<PictureControl>();
        if (areas.HasFlag(Area.Picture)) { fields.AddRange(PictureSettings.Picture); fields.AddRange(PictureSettings.ColorGain); }
        if (areas.HasFlag(Area.Games)) fields.AddRange(PictureSettings.Game);
        if (areas.HasFlag(Area.Lamp))
        {
            try
            {
                if ((await MonitorCompanion.ReadAsync(adb, Token)).GetValueOrDefault("pm2Light") == 1) fields.AddRange(Lamps);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { /* Other categories can still be saved. */ }
        }
        var raw = await PictureSettings.ReadAsync(adb, fields.ToArray(), Token);
        foreach (var field in fields)
            if (raw.TryGetValue(field.Key, out var value) && (field.Accepts(value) || (field.Key == Mode && value is >= 0 and <= 255)))
                result[field.Key] = value;
        if (result.TryGetValue(Mode, out var mode) && !KnownFields[Mode].Accepts(mode))
            await ReportedModeControlAsync(mode);
        if (areas.HasFlag(Area.Sound) && await ReadVolumeAsync() is { } volume) result[Volume] = volume.Value;
        return result;
    }

    // Firmware can report modes missing from the manufacturer's named choices. Only replay
    // an additional mode after observing its numeric ID on this same display.
    private async Task<PictureControl> ReportedModeControlAsync(int? observed = null)
    {
        var field = KnownFields[Mode];
        var path = await DeviceFileAsync("reported-picture-modes");
        var extra = File.Exists(path) ? JsonFiles.Read<HashSet<int>>(path) : [];
        if (observed is >= 0 and <= 255 && extra.Add(observed.Value)) JsonFiles.Write(path, extra);
        return field with { Choices = [.. field.Choices!, .. extra.Where(v => v is >= 0 and <= 255 && !field.Accepts(v))
            .Select(v => (v, $"固件档位 {v}"))] };
    }

    private static Dictionary<string, PresetValues> LoadLibrary(string file) =>
        File.Exists(file) ? JsonFiles.Read<Dictionary<string, PresetValues>>(file) : [];

    private async void SavePreset_Click(object sender, RoutedEventArgs e) => await WorkAsync(async () =>
    {
        var snapshot = await SnapshotAsync(Area.All);
        var active = snapshot.Where(p => IncludedInMode(p.Key, snapshot)).ToDictionary();
        if (active.Count == 0) throw new IOException("当前设备没有可保存的调节值，请检查连接。");
        string file = await DeviceFileAsync("picture-presets");
        var form = new StackPanel { Spacing = 8, MinWidth = 230 };
        var name = new TextBox { Header = "预设名称", MaxLength = 50, PlaceholderText = "例如：夜间游戏" };
        form.Children.Add(name);
        form.Children.Add(Label("包含的设置"));
        Area preferred = Section.SelectedIndex switch { 1 => Area.Games, 2 => Area.Lamp, 3 => Area.Sound, _ => Area.Picture };
        var checks = new Dictionary<Area, CheckBox>();
        foreach (var (area, title) in PresetGroups)
        {
            int count = active.Keys.Count(k => GroupOf(k) == area);
            if (count == 0) continue;
            var check = new CheckBox { Content = $"{title} · {count} 项", IsChecked = area == preferred };
            checks.Add(area, check);
            form.Children.Add(check);
        }
        if (!checks.ContainsKey(preferred)) checks.Values.First().IsChecked = true;
        var error = Label("");
        form.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "保存显示器预设", Content = form,
            PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var title = name.Text.Trim();
            var values = active.Where(p => checks[GroupOf(p.Key)].IsChecked == true).ToDictionary();
            if (title.Length == 0 || values.Count == 0) { error.Text = "请填写名称并选择至少一组设置。"; args.Cancel = true; return; }
            // Re-read at commit so existing device presets survive another edit or an older release.
            try
            {
                var library = LoadLibrary(file);
                if (library.Keys.Contains(title, StringComparer.OrdinalIgnoreCase))
                { error.Text = "已有同名预设，请换一个名称。"; args.Cancel = true; return; }
                library.Add(title, values);
                JsonFiles.Write(file, library);
                selectedPreset = title;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { error.Text = ex.Message; args.Cancel = true; }
        };
        openDialog = dialog;
        ContentDialogResult reply;
        try { reply = await dialog.ShowAsync(); }
        finally { openDialog = null; }
        if (reply != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
        Section.SelectedIndex = 6;
        await RenderAsync();
        Notice.Text = $"已保存「{selectedPreset}」。";
    });

    private async Task RenderPresetsAsync()
    {
        if (adb.Device == null && display == null) { Notice.Text = "选择显示器后可查看它的预设。"; return; }
        string file = await DeviceFileAsync("picture-presets");
        var library = LoadLibrary(file);
        if (library.Count == 0)
            ToolsList.Children.Add(Label("这台显示器还没有预设。调好参数后，点右上角「保存预设」。"));
        else
        {
            var names = library.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var list = new ListView { SelectionMode = ListViewSelectionMode.Single, ItemsSource = names,
                MaxHeight = 216, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(list, "已保存的显示器预设");
            list.SelectedItem = selectedPreset != null && library.ContainsKey(selectedPreset) ? selectedPreset : names[0];
            var details = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 8) };
            void Select()
            {
                selectedPreset = list.SelectedItem as string;
                details.Children.Clear();
                if (selectedPreset == null) return;
                var values = library[selectedPreset];
                foreach (var (area, title) in PresetGroups)
                {
                    var group = values.Where(p => GroupOf(p.Key) == area).Select(Describe).ToArray();
                    if (group.Length == 0) continue;
                    details.Children.Add(new TextBlock { Text = $"{title} · {group.Length} 项", FontSize = 16 });
                    details.Children.Add(Label(string.Join("　·　", group)));
                }
            }
            Select();
            list.SelectionChanged += (_, _) => Select();
            ToolsList.Children.Add(list);
            ToolsList.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var apply = ActionButton("应用预设", async () =>
            {
                var name = (string)list.SelectedItem;
                Notice.Text = $"正在应用「{name}」…";
                try { await ApplyPresetAsync(library[name]); }
                finally { if (!Token.IsCancellationRequested) await RenderAsync(); }
                Notice.Text = $"已应用并回读「{name}」。";
            });
            apply.Style = SavePreset.Style;
            actions.Children.Add(apply);
            actions.Children.Add(ActionButton("更新预设", async () =>
            {
                var name = (string)list.SelectedItem;
                var stored = library[name];
                var scopes = AreasOf(stored);
                var current = await SnapshotAsync(scopes);
                var next = current.Where(p => IncludedInMode(p.Key, current)).ToDictionary();
                if (AreasOf(next) != scopes) throw new IOException("当前设备无法读取原预设中的全部分类。");
                if (!await ConfirmPresetAsync($"更新「{name}」？", "将用显示器的当前读数替换这份预设。", "更新")) return;
                var latest = LoadLibrary(file);
                if (!latest.TryGetValue(name, out var original) || !SameValues(stored, original))
                    throw new IOException("预设已变化，请刷新后重试。");
                latest[name] = next;
                JsonFiles.Write(file, latest);
                await RenderAsync();
                Notice.Text = $"已更新「{name}」。";
            }));
            var remove = new Button { Content = "删除…" };
            remove.Click += async (_, _) => await WorkAsync(async () =>
            {
                var name = (string)list.SelectedItem;
                if (!await ConfirmPresetAsync($"删除「{name}」？", "此预设将从这台显示器的预设列表中移除。", "删除")) return;
                var latest = LoadLibrary(file);
                latest.Remove(name);
                JsonFiles.Write(file, latest);
                selectedPreset = null;
                await RenderAsync();
                Notice.Text = $"已删除「{name}」。";
            });
            actions.Children.Add(remove);
            ToolsList.Children.Add(actions);
        }
        var backup = await DeviceFileAsync("before-preset");
        if (File.Exists(backup))
            ToolsList.Children.Add(ActionButton("恢复使用预设前的设置", async () =>
            {
                var values = JsonFiles.Read<PresetValues>(backup);
                await ApplyPresetAsync(values, restoring: true);
                File.Delete(backup);
                await RenderAsync();
                Notice.Text = "已恢复使用预设前的设置。";
            }));
        Notice.Text = $"当前显示器 · {library.Count} 个预设";
    }

    private async Task<bool> ConfirmPresetAsync(string title, string description, string button)
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = description,
            PrimaryButtonText = button, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        openDialog = dialog;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested; }
        finally { openDialog = null; }
    }

    private static bool SameValues(PresetValues first, PresetValues second) =>
        first.Count == second.Count && first.All(p => second.TryGetValue(p.Key, out var value) && value == p.Value);

    private static Area AreasOf(PresetValues values) => values.Keys.Aggregate((Area)0, (a, k) => a | GroupOf(k));

    private async Task ApplyPresetAsync(PresetValues target, bool restoring = false)
    {
        var current = await SnapshotAsync(AreasOf(target));
        if (target.Count == 0) throw new IOException("这个预设没有可应用的设置。");
        if ((PictureSettings.ColorGain.Any(f => target.ContainsKey(f.Key)) && !target.ContainsKey(Temperature))
            || (Lamps.Skip(1).Any(f => target.ContainsKey(f.Key)) && !target.ContainsKey(MonitorCompanion.Mode.Key)))
            throw new IOException("预设缺少对应的色温或灯光模式。");
        foreach (var (key, value) in target)
        {
            if (!current.TryGetValue(key, out int original)) throw new IOException($"当前设备无法回读「{Describe(new(key, value))}」。");
            if (original != value && KnownFields.TryGetValue(key, out var field))
            {
                if (key == Mode) field = await ReportedModeControlAsync();
                if (!field.Accepts(value) || !field.Accepts(original)) throw new IOException($"该显示器尚未确认「{field.Label}」的档位 {value}。");
            }
        }
        if (target.All(p => current[p.Key] == p.Value)) return;

        // A mode switch can reset the rest of the picture controls. Preserve that group before the first write.
        bool changeMode = target.TryGetValue(Mode, out int mode) && current[Mode] != mode;
        var previous = current.Where(p => target.ContainsKey(p.Key) || (changeMode && GroupOf(p.Key) == Area.Picture)).ToDictionary();
        string backup = await DeviceFileAsync("before-preset");
        if (!restoring)
        {
            var baseline = File.Exists(backup) ? JsonFiles.Read<PresetValues>(backup) : [];
            foreach (var (key, value) in previous) baseline.TryAdd(key, value);
            JsonFiles.Write(backup, baseline);
        }
        try { await WriteSnapshotAsync(target); }
        catch (Exception change) when (!Token.IsCancellationRequested)
        {
            try { await WriteSnapshotAsync(previous); }
            catch (Exception rollback) when (!Token.IsCancellationRequested)
            { throw new IOException($"应用中断：{change.Message} 恢复时遇到问题：{rollback.Message}。可在「我的预设」重试恢复。", change); }
            throw new IOException($"应用中断，已恢复本次操作前的设置。{change.Message}", change);
        }
    }

    private async Task WriteSnapshotAsync(PresetValues target)
    {
        if (adb.Device == null)
        {
            var current = await SnapshotAsync(AreasOf(target));
            foreach (var (key, value) in target)
            {
                if (current.GetValueOrDefault(key, -1) == value) continue;
                if (display == null || key is not (WiredBrightness or WiredContrast) || value < 0)
                    throw new IOException("有线显示器或设置已变化。");
                await Task.Run(() => MonitorPicture.Set(display, key == WiredBrightness, (uint)value), Token);
            }
        }
        else
        {
            async Task WriteField(PictureControl field, int value)
            {
                var read = await PictureSettings.ReadAsync(adb, [field], Token);
                if (read.TryGetValue(field.Key, out var existing) && existing == value) return;
                if (field.Key == Mode && !field.Accepts(value)) field = await ReportedModeControlAsync();
                var actual = Lamps.Contains(field) ? await MonitorCompanion.SetLampAsync(adb, field, value, Token)
                    : await PictureSettings.WriteAsync(adb, field, value, Token);
                if (actual != value) throw new IOException($"设备未确认「{field.Label}」。");
                if (field.Key == Mode) await Task.Delay(800, Token);
            }

            foreach (var field in PictureSettings.Picture.Concat(PictureSettings.Game))
                if (target.TryGetValue(field.Key, out int value)) await WriteField(field, value);
            var colorTemp = PictureSettings.Picture.Single(f => f.Key == Temperature);
            foreach (var field in PictureSettings.ColorGain)
                if (target.TryGetValue(field.Key, out int gain))
                {
                    var read = await PictureSettings.ReadAsync(adb, [field], Token);
                    if (read.TryGetValue(field.Key, out var value) && value == gain) continue;
                    await WriteField(colorTemp, 3);
                    await WriteField(field, gain);
                }
            if (target.TryGetValue(Temperature, out int finalTemperature)) await WriteField(colorTemp, finalTemperature);
            if (target.TryGetValue(MonitorCompanion.Mode.Key, out int finalMode))
            {
                await WriteField(MonitorCompanion.Mode, finalMode);
                foreach (var field in Lamps.Skip(1))
                    if (target.TryGetValue(field.Key, out int value))
                    {
                        var read = await PictureSettings.ReadAsync(adb, [field], Token);
                        if (read.TryGetValue(field.Key, out var actual) && actual == value) continue;
                        int compatible = field == MonitorCompanion.Color ? 2 : field == MonitorCompanion.Temperature ? 0 : finalMode == 2 ? 2 : 0;
                        await WriteField(MonitorCompanion.Mode, compatible);
                        await WriteField(field, value);
                    }
                await WriteField(MonitorCompanion.Mode, finalMode);
            }
            if (target.TryGetValue(Volume, out var level)) await WriteVolumeAsync(level);
        }
        var readback = await SnapshotAsync(AreasOf(target));
        foreach (var entry in target)
            if (!readback.TryGetValue(entry.Key, out int actual) || actual != entry.Value)
                throw new IOException($"设备未确认「{Describe(entry)}」。");
    }
}
