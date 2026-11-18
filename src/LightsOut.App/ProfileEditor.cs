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
    private SizeProfile SelectedProfile => (SizeProfile)((ComboBoxItem)Presets.SelectedItem).Tag;
    private Preset Mode => Enum.Parse<Preset>((string)((ComboBoxItem)SizeMode.SelectedItem).Tag);

    private void SelectProfile(string id)
    {
        editing = true;
        try
        {
            var items = preferences.Profiles.Select(p => new ComboBoxItem { Tag = p, Content = p.Label }).ToArray();
            Presets.ItemsSource = items;
            Presets.SelectedItem = items.First(i => ((SizeProfile)i.Tag).Id == id);
        }
        finally { editing = false; }
        LoadProfile();
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && !editing && Presets.SelectedItem != null) LoadProfile();
    }

    private void ShowPresetSizes(bool expanded)
    {
        var monitor = Monitor;
        var calibrated = double.TryParse(Diagonal.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var inches)
            && double.IsFinite(inches) && inches > 0;
        foreach (var item in Presets.Items.OfType<ComboBoxItem>())
        {
            var profile = (SizeProfile)item.Tag;
            var label = profile.Label;
            if (expanded && monitor != null && calibrated)
            {
                try
                {
                    var plan = LayoutCalculator.Calculate(monitor.Bounds, profile.Layout(inches));
                    var size = plan.ClientArea;
                    var pixels = profile.Mode == Preset.Custom ? "" : $"{size.Width} × {size.Height} px · ";
                    label += $"\n{pixels}约 {plan.EstimatedDiagonalInches:F1} 英寸";
                }
                catch (Exception ex) when (ex is ArgumentException or OverflowException)
                {
                    label += "\n当前屏幕或参数下不可用";
                }
            }
            item.Content = label;
        }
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

    private void SizeEdited(object sender, TextChangedEventArgs e) => Preview();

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
        return new(mode, alignment, w, h, panelInches, inches, ratio);
    }

    private SizeProfile EditedProfile(LayoutRequest layout)
    {
        var profile = SelectedProfile;
        return profile with { Mode = layout.Preset, Ratio = layout.Ratio?.ToString(), Alignment = alignment,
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
        XamlRoot = Body.XamlRoot, RequestedTheme = ElementTheme.Dark, Title = title, Content = content,
        PrimaryButtonText = action, CloseButtonText = "取消"
    };

    private async void SaveProfile_Click(object sender, RoutedEventArgs args)
    {
        if (busy || active != null || pending.HasValue || request == null) return;
        var profile = EditedProfile(request);
        bool copy = ReferenceEquals(sender, CopyProfile);
        var name = new TextBox { Header = "预设名称", Text = copy ? "" : profile.Name, MaxLength = 80,
            PlaceholderText = copy ? "输入新预设名称" : "留空时显示尺寸" };
        var dialog = ProfileDialog(copy ? "另存为新预设" : "保存当前预设", "保存", name);
        dialog.IsPrimaryButtonEnabled = !copy;
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !copy || !string.IsNullOrWhiteSpace(name.Text);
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
                SaveList(preferences with { Profiles = remaining, SelectedId = remaining[0].Id });
                notice = "已删除预设";
            }
        }
        catch (Exception ex) { notice = ex.Message; }
        finally { busy = false; RenderActions(); }
        if (notice != null) Status.Text = notice;
    }
}
