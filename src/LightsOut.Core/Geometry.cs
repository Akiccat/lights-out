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

public enum Preset { Overwatch, Ff14, Custom, Diagonal, Fit, ExactFit }

// Fractions of the distance the client can travel inside the target display.
public readonly record struct RelativePosition(double X, double Y)
{
    public void Validate()
    {
        if (!(X is >= 0 and <= 1 && Y is >= 0 and <= 1))
            throw new ArgumentException("画面位置必须在可移动范围内（0 到 1）。");
    }
}

public readonly record struct AspectRatio(int Width, int Height)
{
    public static AspectRatio Parse(string text)
    {
        var parts = text.Replace('：', ':').Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h) || w <= 0 || h <= 0)
            throw new ArgumentException("宽高比请填写两个正整数，例如 16:10。");
        return new(w, h);
    }

    public AspectRatio Reduced()
    {
        if (Width <= 0 || Height <= 0) throw new ArgumentException("宽高比必须大于零。");
        int a = Width, b = Height;
        while (b != 0) (a, b) = (b, a % b);
        return new(Width / a, Height / a);
    }

    public int HeightFor(int width) => checked((int)(((long)width * Height + Width / 2) / Width));
    public int WidthFor(int height) => checked((int)(((long)height * Width + Height / 2) / Height));
    public override string ToString() => $"{Width}:{Height}";
}

public sealed record LayoutRequest(
    Preset Preset,
    Alignment Alignment = Alignment.Center,
    int? Width = null,
    int? Height = null,
    double PanelDiagonalInches = 31.5,
    double TargetDiagonalInches = 24,
    AspectRatio? Ratio = null,
    RelativePosition? Position = null);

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
        var selectedRatio = request.Ratio ?? (request.Preset is Preset.Ff14 or Preset.Fit or Preset.ExactFit
            ? new AspectRatio(21, 9) : new AspectRatio(16, 9));
        var ratio = selectedRatio.Reduced();
        PixelSize size;
        string aspect;
        switch (request.Preset)
        {
            case Preset.Overwatch:
            case Preset.Diagonal:
                var unitDiagonal = Math.Sqrt((double)ratio.Width * ratio.Width + (double)ratio.Height * ratio.Height);
                var units = Math.Round(request.TargetDiagonalInches * pixelsPerInch / unitDiagonal,
                    MidpointRounding.AwayFromZero);
                if (!double.IsFinite(units) || units < 1 || units > int.MaxValue / Math.Max(ratio.Width, ratio.Height))
                    throw new ArgumentException($"目标英寸无法转换为有效的 {selectedRatio} 区域。");
                size = new((int)units * ratio.Width, (int)units * ratio.Height);
                aspect = selectedRatio.ToString();
                break;
            case Preset.Ff14:
            case Preset.Fit:
                size = (long)monitor.Width * ratio.Height <= (long)monitor.Height * ratio.Width
                    ? new(monitor.Width, ratio.HeightFor(monitor.Width))
                    : new(ratio.WidthFor(monitor.Height), monitor.Height);
                aspect = $"近 {selectedRatio}";
                break;
            case Preset.ExactFit:
                var multiple = Math.Min(monitor.Width / ratio.Width, monitor.Height / ratio.Height);
                size = new(multiple * ratio.Width, multiple * ratio.Height);
                aspect = $"精确 {selectedRatio}";
                break;
            case Preset.Custom:
                if (request.Width is null || request.Height is null)
                    throw new ArgumentException("自定义尺寸需要同时指定宽和高。");
                size = new PixelSize(request.Width.Value, request.Height.Value);
                if (request.Ratio != null && size.Width > 0 && size.Height > 0 &&
                    ratio.HeightFor(size.Width) != size.Height && ratio.WidthFor(size.Height) != size.Width)
                    throw new ArgumentException($"像素尺寸与所选比例 {selectedRatio} 不符。");
                aspect = request.Ratio == null ? "自由比例" : $"约 {selectedRatio}";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(request));
        }

        if (size.Width <= 0 || size.Height <= 0 || size.Width > monitor.Width || size.Height > monitor.Height)
            throw new ArgumentException($"请求 {size.Width}×{size.Height} 超出显示器 {monitor.Width}×{monitor.Height} 或不是正整数；不会自动缩小。");

        request.Position?.Validate();
        var x = checked(monitor.X + Offset(monitor.Width - size.Width, (int)request.Alignment % 3, request.Position?.X));
        var y = checked(monitor.Y + Offset(monitor.Height - size.Height, (int)request.Alignment / 3, request.Position?.Y));
        var diagonal = Math.Sqrt((double)size.Width * size.Width + (double)size.Height * size.Height) / pixelsPerInch;
        return new LayoutPlan(new PixelRect(x, y, size.Width, size.Height), diagonal,
            size.Width / pixelsPerInch * 2.54, size.Height / pixelsPerInch * 2.54, aspect);
    }

    private static int Offset(int remainder, int alignment, double? fraction) => fraction.HasValue
        ? (int)Math.Round(remainder * fraction.Value, MidpointRounding.AwayFromZero) : alignment switch
    {
        0 => 0, 1 => remainder / 2, 2 => remainder,
        _ => throw new ArgumentOutOfRangeException(nameof(alignment))
    };
}
