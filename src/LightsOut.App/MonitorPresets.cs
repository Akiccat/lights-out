using LightsOut.App.MonitorTools;
using LightsOut.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using PresetValues = System.Collections.Generic.Dictionary<string, int>;

namespace LightsOut.App;

public sealed partial class MonitorPanel
{
    [Flags]
    private enum Area { None = 0, Picture = 1, Games = 2, Sound = 8, All = Picture | Games | Sound }
    private const string Volume = "media_volume";
    private const string Temperature = "picture_color_temperature", Mode = "picture_mode";
    private static readonly (Area Area, string Title)[] PresetGroups =
        [(Area.Picture, "显示参数"), (Area.Games, "游戏辅助"), (Area.Sound, "媒体音量")];
    private static readonly PictureControl[] WirelessFields = [.. PictureSettings.Picture, .. PictureSettings.ColorGain, .. PictureSettings.Game, PictureSettings.HdrTone];
    private static readonly Dictionary<string, PictureControl> KnownFields = WirelessFields.ToDictionary(f => f.Key);
    private string? selectedPreset;

    private static Area GroupOf(string key)
    {
        if (key == Volume) return Area.Sound;
        if (key is "ddc_brightness" or "ddc_contrast" || key.StartsWith("atmosphere_light_", StringComparison.Ordinal)) return Area.None;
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
        var name = entry.Key == Volume ? "媒体音量" : entry.Key;
        return $"{name} {entry.Value}";
    }

    private static bool IncludedInMode(string key, PresetValues values) =>
        !PictureSettings.ColorGain.Any(f => f.Key == key) || values.GetValueOrDefault(Temperature, -1) == PictureSettings.CustomTemperature;

    private async Task<PresetValues> SnapshotAsync(Area areas)
    {
        var result = new PresetValues();
        if (!Connected) return result;

        var fields = new List<PictureControl>();
        if (areas.HasFlag(Area.Picture)) { fields.AddRange(PictureSettings.Picture); fields.AddRange(PictureSettings.ColorGain); fields.Add(PictureSettings.HdrTone); }
        if (areas.HasFlag(Area.Games)) fields.AddRange(PictureSettings.Game);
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
        Area preferred = CurrentSection switch { MonitorSection.Games => Area.Games, MonitorSection.Sources => Area.Sound, _ => Area.Picture };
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
        await NavigateAsync(MonitorSection.Presets);
        Notice.Text = $"已保存「{selectedPreset}」。";
    });

    private async Task RenderPresetsAsync()
    {
        if (!Connected) { Notice.Text = "连接显示器后可查看它的预设。"; return; }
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
                if (AreasOf(values) == Area.None) details.Children.Add(Label("此预设没有当前版本可应用的设置。"));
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
                if (scopes == Area.None) throw new IOException("此预设没有当前版本可更新的设置。");
                var current = await SnapshotAsync(scopes);
                var next = current.Where(p => IncludedInMode(p.Key, current)).ToDictionary();
                if (AreasOf(next) != scopes) throw new IOException("当前设备无法读取原预设中的全部分类。");
                if (!await ConfirmActionAsync($"更新「{name}」？", "将用显示器的当前读数替换这份预设。", "更新")) return;
                var latest = LoadLibrary(file);
                if (!latest.TryGetValue(name, out var original) || !SameValues(stored, original))
                    throw new IOException("预设已变化，请刷新后重试。");
                foreach (var entry in original.Where(p => GroupOf(p.Key) == Area.None || p.Key == PictureSettings.HdrTone.Key))
                    next.TryAdd(entry.Key, entry.Value);
                latest[name] = next;
                JsonFiles.Write(file, latest);
                await RenderAsync();
                Notice.Text = $"已更新「{name}」。";
            }));
            var remove = new Button { Content = "删除…" };
            remove.Click += async (_, _) => await WorkAsync(async () =>
            {
                var name = (string)list.SelectedItem;
                if (!await ConfirmActionAsync($"删除「{name}」？", "此预设将从这台显示器的预设列表中移除。", "删除")) return;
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
        if (File.Exists(backup) && AreasOf(JsonFiles.Read<PresetValues>(backup)) != Area.None)
            ToolsList.Children.Add(ActionButton("恢复使用预设前的设置", async () =>
            {
                var values = JsonFiles.Read<PresetValues>(backup);
                await ApplyPresetAsync(values, restoring: true);
                var retired = values.Where(p => GroupOf(p.Key) == Area.None).ToDictionary();
                if (retired.Count == 0) File.Delete(backup);
                else JsonFiles.Write(backup, retired);
                await RenderAsync();
                Notice.Text = "已恢复使用预设前的设置。";
            }));
        Notice.Text = $"当前显示器 · {library.Count} 个预设";
    }

    /// <summary>
    /// 确认弹窗的按钮自己画。ContentDialog 只会把强调色给「默认按钮」，把默认按钮设成取消时，
    /// 被涂成强调色的就是取消，真正要执行的动作反而是灰的；内置按钮行还会等分整个对话框宽度。
    /// 这里沿用页面的卡片配色，只摆一行右对齐的按钮。
    /// </summary>
    private async Task<bool> ConfirmActionAsync(string title, string description, string button)
    {
        static Microsoft.UI.Xaml.Media.SolidColorBrush Fill(byte r, byte g, byte b) =>
            new(global::Windows.UI.Color.FromArgb(255, r, g, b));
        var cream = Fill(0xFF, 0xF9, 0xEA);
        var confirm = new Button
        {
            Content = button, MinWidth = 88, Padding = new Thickness(20, 6, 20, 6),
            CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(0)
        };
        confirm.Resources["ButtonBackground"] = Fill(0xAC, 0x47, 0x36);
        confirm.Resources["ButtonBackgroundPointerOver"] = Fill(0xBB, 0x53, 0x3F);
        confirm.Resources["ButtonBackgroundPressed"] = Fill(0x93, 0x39, 0x2B);
        confirm.Resources["ButtonForeground"] = cream;
        confirm.Resources["ButtonForegroundPointerOver"] = cream;
        confirm.Resources["ButtonForegroundPressed"] = cream;
        var cancel = new Button
        {
            Content = "取消", MinWidth = 88, Padding = new Thickness(20, 6, 20, 6),
            CornerRadius = new CornerRadius(16)
        };
        var body = new StackPanel { Spacing = 6, MaxWidth = 380 };
        body.Children.Add(new TextBlock
        {
            Text = title, FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Foreground = Fill(0x29, 0x29, 0x23)
        });
        body.Children.Add(new TextBlock
        {
            Text = description, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Foreground = Fill(0x59, 0x54, 0x45), Margin = new Thickness(0, 0, 0, 12)
        });
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        actions.Children.Add(confirm);
        actions.Children.Add(cancel);
        body.Children.Add(actions);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Content = body, MinWidth = 420 };
        bool accepted = false;
        confirm.Click += (_, _) => { accepted = true; dialog.Hide(); };
        cancel.Click += (_, _) => dialog.Hide();
        openDialog = dialog;
        try { await dialog.ShowAsync(); }
        finally { openDialog = null; }
        return accepted && !Token.IsCancellationRequested;
    }

    private static bool SameValues(PresetValues first, PresetValues second) =>
        first.Count == second.Count && first.All(p => second.TryGetValue(p.Key, out var value) && value == p.Value);

    private static Area AreasOf(PresetValues values) => values.Keys.Aggregate((Area)0, (a, k) => a | GroupOf(k));

    private async Task ApplyPresetAsync(PresetValues target, bool restoring = false)
    {
        target = target.Where(p => GroupOf(p.Key) != Area.None).ToDictionary();
        if (target.Count == 0) throw new IOException("这个预设没有可应用的设置。");
        var current = await SnapshotAsync(AreasOf(target));
        if (PictureSettings.ColorGain.Any(f => target.ContainsKey(f.Key)) && !target.ContainsKey(Temperature))
            throw new IOException("预设缺少对应的色温模式。");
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
        if (!Connected) throw new IOException("显示器已断开连接。");
        async Task WriteField(PictureControl field, int value)
        {
            var read = await PictureSettings.ReadAsync(adb, [field], Token);
            if (read.TryGetValue(field.Key, out var existing) && existing == value) return;
            if (field.Key == Mode && !field.Accepts(value)) field = await ReportedModeControlAsync();
            var actual = await PictureSettings.WriteAsync(adb, field, value, Token);
            if (actual != value) throw new IOException($"设备未确认「{field.Label}」。");
            if (field.Key is Mode or PictureSettings.Mode320Key or PictureSettings.FreeSyncKey)
                await Task.Delay(2000, Token);
        }

        // FreeSync 会把设备锁在游戏模式，320Hz 又改写同一个 EDID，两者必须先于画面模式落地。
        foreach (var field in new[] { PictureSettings.FreeSync, PictureSettings.Mode320 })
            if (target.TryGetValue(field.Key, out int sync)) await WriteField(field, sync);
        foreach (var field in PictureSettings.Picture.Concat(PictureSettings.Game)
                     .Where(f => f.Key != PictureSettings.Mode320Key && f.Key != PictureSettings.FreeSyncKey))
            if (target.TryGetValue(field.Key, out int value)) await WriteField(field, value);
        var colorTemp = PictureSettings.Picture.Single(f => f.Key == Temperature);
        foreach (var field in PictureSettings.ColorGain)
            if (target.TryGetValue(field.Key, out int gain))
            {
                var read = await PictureSettings.ReadAsync(adb, [field], Token);
                if (read.TryGetValue(field.Key, out var value) && value == gain) continue;
                await WriteField(colorTemp, PictureSettings.CustomTemperature);
                await WriteField(field, gain);
            }
        if (target.TryGetValue(Temperature, out int finalTemperature)) await WriteField(colorTemp, finalTemperature);
        if (target.TryGetValue(PictureSettings.HdrTone.Key, out int mapping)) await WriteField(PictureSettings.HdrTone, mapping);
        if (target.TryGetValue(PictureSettings.Response.Key, out int response)) await WriteField(PictureSettings.Response, response);
        if (target.TryGetValue(PictureSettings.Gamut.Key, out int gamut)) await WriteField(PictureSettings.Gamut, gamut);
        if (target.TryGetValue(Volume, out var level)) await WriteVolumeAsync(level);
        var readback = await SnapshotAsync(AreasOf(target));
        foreach (var entry in target)
            if (!readback.TryGetValue(entry.Key, out int actual) || actual != entry.Value)
                throw new IOException($"设备未确认「{Describe(entry)}」。");
    }
}
