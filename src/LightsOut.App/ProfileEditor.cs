using System.Globalization;
using LightsOut.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private const string FreeRatio = "自由比例";
    private const string OtherRatio = "其他比例…";
    private static readonly string[] Ratios = ["1:1", "4:3", "5:4", "3:2", "16:10", "16:9", "21:9", "24:10", "32:9", "9:16"];
    private SizeProfile SelectedProfile { get; set; } = null!;
    private readonly Dictionary<Preset, string> lastInCategory = [];
    private Preset Mode => Enum.Parse<Preset>((string)((ComboBoxItem)SizeMode.SelectedItem).Tag);

    private void SelectProfile(string id)
    {
        SelectedProfile = preferences.Profiles.First(p => p.Id == id);
        lastInCategory[SelectedProfile.Category] = id;
        RefreshPresetList();
        LoadProfile();
    }

    private IEnumerable<SizeProfile> ProfilesIn(Preset category)
    {
        var group = preferences.Profiles.Where(p => p.Category == category);
        return category switch
        {
            Preset.Diagonal => group.OrderBy(p => p.Inches),
            Preset.Custom => group.OrderBy(p => p.Width).ThenBy(p => p.Height),
            _ => group.OrderBy(p =>
            {
                var ratio = AspectRatio.Parse(p.Ratio!);
                return (double)ratio.Width / ratio.Height;
            }).ThenBy(p => p.Mode)
        };
    }

    private void RefreshPresetList()
    {
        var category = SelectedProfile.Category;
        double.TryParse(Diagonal.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var inches);
        var monitor = Monitor;
        var rows = ProfilesIn(category).Select(p => new PresetListRow(p, monitor, inches)).ToArray();
        var selected = rows.First(r => r.Profile.Id == SelectedProfile.Id);
        editing = true;
        try
        {
            foreach (var tab in PresetGroups.Items)
            {
                var family = Enum.Parse<Preset>((string)tab.Tag);
                tab.IsEnabled = preferences.Profiles.Exists(p => p.Category == family);
                if (family == category) PresetGroups.SelectedItem = tab;
            }
            SpecHeader.Text = category switch
            {
                Preset.Diagonal => "对角线 / 宽高比",
                Preset.Fit => "宽高比 / 铺满方式",
                _ => "分辨率 (px)"
            };
            ResultHeader.Text = category == Preset.Custom ? "估算对角线" : "分辨率 (px)";
            FitHint.Visibility = category == Preset.Fit ? Visibility.Visible : Visibility.Collapsed;
            Presets.ItemsSource = rows;
            Presets.SelectedItem = selected;
        }
        finally { editing = false; }
        if (Presets.IsLoaded) Presets.ScrollIntoView(selected);
    }

    private void PresetGroupChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!initialized || editing || sender.SelectedItem is not { } item) return;
        var category = Enum.Parse<Preset>((string)item.Tag);
        if (category == SelectedProfile.Category) return;
        var profiles = ProfilesIn(category).ToArray();
        if (profiles.Length == 0) return;
        var id = lastInCategory.GetValueOrDefault(category);
        SelectProfile((profiles.FirstOrDefault(p => p.Id == id) ?? profiles[0]).Id);
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || editing) return;
        if (Presets.SelectedItem is not PresetListRow row)
        {
            Presets.SelectedItem = Presets.Items.OfType<PresetListRow>().FirstOrDefault(r => r.Profile.Id == SelectedProfile.Id);
            return;
        }
        if (row.Profile == SelectedProfile) return;
        SelectedProfile = row.Profile;
        lastInCategory[SelectedProfile.Category] = SelectedProfile.Id;
        LoadProfile();
    }

    private void LoadProfile()
    {
        var profile = SelectedProfile;
        editing = true;
        try
        {
            SizeMode.SelectedItem = SizeMode.Items.Cast<ComboBoxItem>().Single(i => (string)i.Tag == profile.Mode.ToString());
            ConfigureRatio(profile.Ratio);
            TargetInches.Text = profile.Inches.ToString("G", CultureInfo.CurrentCulture);
            WidthInput.Text = profile.Width.ToString();
            HeightInput.Text = profile.Height.ToString();
            alignment = profile.Alignment;
            freePosition = profile.Position;
            Clip.IsChecked = profile.Clip;
        }
        finally { editing = false; }
        RefreshFields();
        Preview();
    }

    private string? RatioSelection() => (RatioChoice.SelectedItem as string) switch
    {
        FreeRatio or null => null,
        OtherRatio => RatioText.Text,
        var ratio => ratio
    };

    private void ConfigureRatio(string? ratio)
    {
        string[] choices = Mode == Preset.Custom ? [FreeRatio, .. Ratios, OtherRatio] : [.. Ratios, OtherRatio];
        ratio ??= Mode == Preset.Custom ? null : "16:9";
        RatioChoice.ItemsSource = choices;
        RatioChoice.SelectedItem = ratio == null ? FreeRatio : Ratios.Contains(ratio) ? ratio : OtherRatio;
        RatioText.Text = ratio ?? "";
    }

    private void RefreshFields()
    {
        var diagonal = Mode == Preset.Diagonal;
        TargetInches.Visibility = diagonal ? Visibility.Visible : Visibility.Collapsed;
        InchesColumn.Width = diagonal ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        // 列宽归零时必须同时清掉列间距，否则「宽高比」整行会比上下控件右移一个间距。
        SizeGrid.ColumnSpacing = diagonal ? 10 : 0;
        CustomInputs.Visibility = Mode == Preset.Custom ? Visibility.Visible : Visibility.Collapsed;
        RatioText.Visibility = Equals(RatioChoice.SelectedItem, OtherRatio) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || editing || SizeMode.SelectedItem == null) return;
        var ratio = RatioSelection();
        editing = true;
        try
        {
            ConfigureRatio(ratio);
            if (Mode == Preset.Custom && request is { } previous && Monitor is { } monitor)
            {
                var size = LayoutCalculator.Calculate(monitor.Bounds, previous).ClientArea;
                WidthInput.Text = size.Width.ToString();
                HeightInput.Text = size.Height.ToString();
            }
        }
        finally { editing = false; }
        RefreshFields();
        Preview();
    }

    private void RatioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || editing) return;
        RefreshFields();
        UpdateLinkedPixels(WidthInput);
        Preview();
    }

    private void RatioTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!initialized || editing || !Equals(RatioChoice.SelectedItem, OtherRatio)) return;
        UpdateLinkedPixels(WidthInput);
        Preview();
    }

    private void PixelsChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (!initialized || editing) return;
        UpdateLinkedPixels(sender);
        Preview();
    }

    private void UpdateLinkedPixels(TextBox source)
    {
        if (Mode != Preset.Custom || RatioSelection() is not { } text ||
            !int.TryParse(source.Text, out var pixels) || pixels <= 0) return;
        editing = true;
        try
        {
            var ratio = AspectRatio.Parse(text);
            if (source == HeightInput) WidthInput.Text = ratio.WidthFor(pixels).ToString();
            else HeightInput.Text = ratio.HeightFor(pixels).ToString();
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException) { /* Preview reports incomplete or out-of-range input. */ }
        finally { editing = false; }
    }

    private void SizeEdited(object sender, TextChangedEventArgs e)
    {
        if (!initialized || editing) return;
        if (ReferenceEquals(sender, Diagonal)) RefreshPresetList();
        Preview();
    }

    private LayoutRequest ReadLayout(double panelInches)
    {
        var mode = Mode;
        AspectRatio? ratio = RatioSelection() is { } value ? AspectRatio.Parse(value) : null;
        double inches = 24;
        if (mode == Preset.Diagonal && (!double.TryParse(TargetInches.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out inches)
            || !double.IsFinite(inches) || inches <= 0))
            throw new ArgumentException("请输入大于零的目标画面对角线。");
        int w = 0, h = 0;
        if (mode == Preset.Custom && (!int.TryParse(WidthInput.Text, out w) || !int.TryParse(HeightInput.Text, out h)))
            throw new ArgumentException("宽度和高度需要填写正整数。");
        return new(mode, alignment, w, h, panelInches, inches, ratio, freePosition);
    }

    private SizeProfile EditedProfile(LayoutRequest layout)
    {
        var profile = SelectedProfile;
        return profile with { Mode = layout.Preset, Ratio = layout.Ratio?.ToString(), Alignment = layout.Alignment, Position = layout.Position,
            Inches = layout.Preset == Preset.Diagonal ? layout.TargetDiagonalInches : profile.Inches,
            Width = layout.Preset == Preset.Custom ? layout.Width!.Value : profile.Width,
            Height = layout.Preset == Preset.Custom ? layout.Height!.Value : profile.Height, Clip = Clip.IsChecked == true };
    }

    private void PersistProfile(SizeProfile profile, string? gameProcess)
    {
        var profiles = new List<SizeProfile>(preferences.Profiles);
        int index = profiles.FindIndex(p => p.Id == profile.Id);
        if (index < 0) profiles.Add(profile); else profiles[index] = profile;
        SaveList(preferences with { Profiles = profiles, SelectedId = profile.Id,
            DeviceId = Monitor?.DeviceId, GameProcess = gameProcess ?? preferences.GameProcess });
    }

    private void SaveList(ProfileSettings next)
    {
        JsonFiles.Write(Config, next);
        preferences = next;
        SelectProfile(next.SelectedId);
    }

    private ContentDialog ProfileDialog(string title, string action, object content) => new()
    {
        XamlRoot = Body.XamlRoot, RequestedTheme = Body.ActualTheme, Title = title, Content = content,
        PrimaryButtonText = action, CloseButtonText = "取消"
    };

    private async void SaveProfile_Click(object sender, RoutedEventArgs args)
    {
        if (busy || active != null || pending.HasValue || request == null) return;
        var profile = EditedProfile(request);
        bool copy = ReferenceEquals(sender, CopyProfile);
        var name = new TextBox { Header = "预设名称（可选）", Text = copy ? "" : profile.Name, MaxLength = 80,
            PlaceholderText = "留空时按尺寸显示" };
        var dialog = ProfileDialog(copy ? "另存为新预设" : "保存当前预设", "保存", name);
        string? notice = null;
        busy = true; RenderActions();
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                profile = profile with { Id = copy ? Guid.NewGuid().ToString("N") : profile.Id, Name = name.Text.Trim() };
                PersistProfile(profile, Game?.Identity.ProcessName);
                notice = $"已保存「{profile.Label}」";
            }
        }
        catch (Exception ex) { notice = ex.Message; }
        finally { busy = false; RenderActions(); }
        if (notice != null) Status.Text = notice;
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs args)
    {
        if (busy || active != null || pending.HasValue || preferences.Profiles.Count < 2) return;
        var profile = SelectedProfile;
        var dialog = ProfileDialog("删除尺寸预设", "删除", $"删除「{profile.Label}」？");
        string? notice = null;
        busy = true; RenderActions();
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var remaining = preferences.Profiles.Where(p => p.Id != profile.Id).ToList();
                var next = remaining.FirstOrDefault(p => p.Category == profile.Category) ?? remaining[0];
                SaveList(preferences with { Profiles = remaining, SelectedId = next.Id });
                notice = "已删除预设";
            }
        }
        catch (Exception ex) { notice = ex.Message; }
        finally { busy = false; RenderActions(); }
        if (notice != null) Status.Text = notice;
    }
}
