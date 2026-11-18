namespace LightsOut.Core;

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelSize(int Width, int Height);

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => checked(X + Width);
    public int Bottom => checked(Y + Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public override string ToString() => $"{Width}×{Height} @ ({X}, {Y})";
}

public enum Alignment
{
    TopLeft, Top, TopRight,
    Left, Center, Right,
    BottomLeft, Bottom, BottomRight
}

public enum Preset { Overwatch, Ff14, Custom }

public sealed record LayoutRequest(
    Preset Preset,
    Alignment Alignment = Alignment.Center,
    int? Width = null,
    int? Height = null,
    double PanelDiagonalInches = 31.5,
    double TargetDiagonalInches = 24);

public sealed record LayoutPlan(PixelRect ClientArea, double EstimatedDiagonalInches,
    double EstimatedWidthCm, double EstimatedHeightCm, string AspectLabel);

public static class LayoutCalculator
{
    public static LayoutPlan Calculate(PixelRect monitor, LayoutRequest request)
    {
        if (monitor.IsEmpty)
            throw new ArgumentException("显示器像素范围无效。");
        _ = monitor.Right;
        _ = monitor.Bottom;
        if (!Enum.IsDefined(request.Preset) || !Enum.IsDefined(request.Alignment))
            throw new ArgumentException("预设或对齐方式无效。");
        if (!double.IsFinite(request.PanelDiagonalInches) || request.PanelDiagonalInches <= 0
            || !double.IsFinite(request.TargetDiagonalInches) || request.TargetDiagonalInches <= 0)
            throw new ArgumentException("显示器和目标对角线必须是有限的正数。");

        var monitorDiagonalPixels = Math.Sqrt((double)monitor.Width * monitor.Width
                                              + (double)monitor.Height * monitor.Height);
        var pixelsPerInch = monitorDiagonalPixels / request.PanelDiagonalInches;
        PixelSize size;
        string aspect;
        switch (request.Preset)
        {
            case Preset.Overwatch:
                // A multiple of (16, 9) preserves the aspect ratio even with odd heights.
                var units = Math.Round(request.TargetDiagonalInches * pixelsPerInch / Math.Sqrt(337),
                    MidpointRounding.AwayFromZero);
                if (units < 1 || units > int.MaxValue / 16)
                    throw new ArgumentException("目标英寸无法转换为有效的 16:9 区域。");
                size = new PixelSize(checked((int)units * 16), checked((int)units * 9));
                aspect = "16:9";
                break;
            case Preset.Ff14:
                // Use full width when possible; also support monitors wider than 7:3.
                var width = Math.Min(monitor.Width, (int)Math.Min(int.MaxValue,
                    Math.Floor(monitor.Height * (7d / 3))));
                var height = checked((int)Math.Round(width * (3d / 7), MidpointRounding.AwayFromZero));
                size = new PixelSize(width, height);
                aspect = "近 21:9";
                break;
            case Preset.Custom:
                if (request.Width is null || request.Height is null)
                    throw new ArgumentException("自定义尺寸需要同时指定宽和高。");
                size = new PixelSize(request.Width.Value, request.Height.Value);
                aspect = "自定义";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(request));
        }

        if (size.Width <= 0 || size.Height <= 0 || size.Width > monitor.Width || size.Height > monitor.Height)
            throw new ArgumentException($"请求 {size.Width}×{size.Height} 超出显示器 {monitor.Width}×{monitor.Height} 或不是正整数；不会自动缩小。");

        var column = (int)request.Alignment % 3;
        var row = (int)request.Alignment / 3;
        var x = checked(monitor.X + Offset(monitor.Width - size.Width, column));
        var y = checked(monitor.Y + Offset(monitor.Height - size.Height, row));
        var diagonal = Math.Sqrt((double)size.Width * size.Width + (double)size.Height * size.Height) / pixelsPerInch;
        return new LayoutPlan(new PixelRect(x, y, size.Width, size.Height), diagonal,
            size.Width / pixelsPerInch * 2.54, size.Height / pixelsPerInch * 2.54, aspect);
    }

    private static int Offset(int remainder, int position) => position switch
    {
        0 => 0, 1 => remainder / 2, 2 => remainder,
        _ => throw new ArgumentOutOfRangeException(nameof(position))
    };
}
