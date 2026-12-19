using System.Globalization;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.Host;

internal sealed class CommandLine
{
    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    internal string Command { get; }

    internal CommandLine(string[] args)
    {
        Command = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
        for (var i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"无法识别参数：{key}");
            key = key[2..];
            var value = key is "json" or "windowed" or "blackout" or "shrink" or "clip" or "direct-unlock" or "position-only" or "thumbnail-only" ? "true"
                : ++i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i]
                : throw new ArgumentException($"--{key} 缺少参数值。");
            if (!values.TryAdd(key, value)) throw new ArgumentException($"重复参数：--{key}");
        }
        string[] layout = ["display", "preset", "width", "height", "align", "position-x", "position-y", "panel-inches", "target-inches", "ratio"];
        string[] allowed = Command switch
        {
            "help" or "--help" or "-h" or "restore" or "status" => [],
            "displays" or "windows" => ["json"],
            "plan" => layout,
            "apply" => [.. layout, "hwnd", "pid", "started", "windowed", "blackout", "shrink", "clip", "direct-unlock", "position-only", "thumbnail-only"],
            "recover" => ["session"],
            _ => throw new ArgumentException($"未知命令：{Command}。运行 help 查看帮助。")
        };
        foreach (var key in values.Keys)
            if (!allowed.Contains(key, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"{Command} 不支持 --{key}。");
    }

    internal bool Has(string name) => values.ContainsKey(name);
    internal string Require(string name) => values.TryGetValue(name, out var value) ? value
        : throw new ArgumentException($"缺少 --{name}。");
    internal int Integer(string name) => int.TryParse(Require(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
        ? result : throw new ArgumentException($"--{name} 必须是有效整数。");
    internal long Long(string name) => long.TryParse(Require(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
        ? result : throw new ArgumentException($"--{name} 必须是有效整数。");

    internal long Handle()
    {
        var value = Require("hwnd");
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!long.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var result) || result <= 0)
            throw new ArgumentException("--hwnd 必须是有效的正数窗口句柄，可以使用 0x 前缀。");
        return result;
    }

    internal DisplayInfo Display()
    {
        var displays = DesktopCatalog.Displays();
        if (!Has("display")) return displays.FirstOrDefault(d => d.IsPrimary)
            ?? throw new InvalidOperationException("没有可用主显示器，请用 --display 指定。");
        var selected = Require("display");
        return displays.SingleOrDefault(d => d.DeviceName.Equals(selected, StringComparison.OrdinalIgnoreCase)
                                               || d.DeviceId.Equals(selected, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException("没有找到指定显示器。运行 displays 查看当前设备名称。");
    }

    internal LayoutRequest Layout()
    {
        var preset = Require("preset").ToLowerInvariant() switch
        {
            "overwatch" => Preset.Overwatch,
            "ff14" => Preset.Ff14,
            "custom" => Preset.Custom,
            "diagonal" => Preset.Diagonal,
            "fit" => Preset.Fit,
            "exactfit" => Preset.ExactFit,
            _ => throw new ArgumentException("尺寸方式支持 diagonal、fit、exactfit 和 custom。")
        };
        if (preset != Preset.Custom && (Has("width") || Has("height")))
            throw new ArgumentException("固定像素宽高应使用 --preset custom。");
        var alignment = values.GetValueOrDefault("align", "center").ToLowerInvariant() switch
        {
            "top-left" => Alignment.TopLeft, "top" => Alignment.Top, "top-right" => Alignment.TopRight,
            "left" => Alignment.Left, "center" => Alignment.Center, "right" => Alignment.Right,
            "bottom-left" => Alignment.BottomLeft, "bottom" => Alignment.Bottom, "bottom-right" => Alignment.BottomRight,
            _ => throw new ArgumentException("对齐只支持 top-left/top/top-right/left/center/right/bottom-left/bottom/bottom-right。")
        };
        RelativePosition? position = null;
        if (Has("position-x") || Has("position-y"))
        {
            if (Has("align") || !Has("position-x") || !Has("position-y"))
                throw new ArgumentException("自由定位需要同时指定 --position-x 和 --position-y，并省略 --align。");
            position = new RelativePosition(Number("position-x", 0), Number("position-y", 0));
        }
        return new LayoutRequest(preset, alignment, Has("width") ? Integer("width") : null,
            Has("height") ? Integer("height") : null, Number("panel-inches", 31.5), Number("target-inches", 24),
            Has("ratio") ? AspectRatio.Parse(Require("ratio")) : null, position);
    }

    private double Number(string name, double fallback) => !Has(name) ? fallback
        : double.TryParse(Require(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value : throw new ArgumentException($"--{name} 必须是有效数字，使用小数点。");
}
