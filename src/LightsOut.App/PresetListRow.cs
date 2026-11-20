using LightsOut.Core;
using Microsoft.UI.Xaml;

namespace LightsOut.App;

public sealed partial class PresetListRow
{
    internal SizeProfile Profile { get; }
    public string Title { get; }
    public string Detail { get; }
    public Visibility DetailVisibility => Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Result { get; }
    private string Hint { get; }
    public string Description => $"{Profile.Label}，{Hint}";

    internal PresetListRow(SizeProfile profile, DisplayInfo? monitor, double panelInches)
    {
        Profile = profile;
        bool named = !string.IsNullOrWhiteSpace(profile.Name);
        Title = named ? profile.Name : profile.Specification;
        Detail = named ? profile.Specification : "";
        if (monitor == null || !double.IsFinite(panelInches) || panelInches <= 0)
        {
            Result = "—";
            Hint = monitor == null ? "请选择目标显示器" : "请填写显示器实际对角线";
            return;
        }

        try
        {
            var layout = LayoutCalculator.Calculate(monitor.Bounds, profile.Layout(panelInches));
            string pixels = $"{layout.ClientArea.Width} × {layout.ClientArea.Height}";
            string diagonal = $"约 {layout.EstimatedDiagonalInches:F1} 英寸";
            Result = profile.Mode == Preset.Custom ? diagonal : pixels;
            Hint = $"{pixels} px · {diagonal}";
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            Result = "不适用";
            Hint = ex.Message;
        }
    }

    public override string ToString() => Description;
}
