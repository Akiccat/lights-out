using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record ScreenLight(int Mode, int Illumination, int Temperature, int Color);

/// <summary>
/// Controls the panel's atmosphere light. The firmware stores the mode, brightness, colour
/// temperature and colour as global settings, but it only moves the light when the vendor
/// light interface is called, so every change writes the settings and then submits the action.
/// </summary>
internal static class MonitorLight
{
    internal const string ModeKey = "atmosphere_light_switcher_pm2";
    internal const string IlluminationKey = "atmosphere_light_illumination";
    internal const string TemperatureKey = "atmosphere_light_color_temp";
    internal const string ColorKey = "atmosphere_light_color_value";

    internal static readonly PictureControl Mode = new("炫彩灯模式", ModeKey, 0, 0,
        [(0, "照明"), (1, "屏幕同色"), (2, "纯色"), (3, "七彩梦境（循环）"), (4, "关闭")], AllowFirstSelection: true);
    // The television stores brightness as 0-14 and shows it as 1-15.
    internal static readonly PictureControl Illumination = new("亮度挡位", IlluminationKey, 1, 15);
    internal static readonly PictureControl Temperature = new("照明色温", TemperatureKey, 0, 0,
        [(0, "2700K"), (1, "4000K"), (2, "6500K")], AllowFirstSelection: true);
    internal static readonly PictureControl ColorValue = new("纯色颜色", ColorKey, 0, 0,
        [(0, "冰蓝"), (1, "流金"), (2, "天青"), (3, "草地"), (4, "日落")], AllowFirstSelection: true);

    internal static bool IsLightKey(string key) => key.StartsWith("atmosphere_light_", StringComparison.Ordinal);

    internal static async Task<ScreenLight?> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        var text = await adb.ShellAsync(["settings", "get", "global", ModeKey, "&&",
            "settings", "get", "global", IlluminationKey, "&&",
            "settings", "get", "global", TemperatureKey, "&&",
            "settings", "get", "global", ColorKey], token);
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 4) return null;
        var values = new int[4];
        for (int index = 0; index < lines.Length; index++)
            if (!int.TryParse(lines[index], CultureInfo.InvariantCulture, out values[index])) return null;
        return new(values[0], values[1], values[2], values[3]);
    }

    internal static async Task<int> WriteAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        var current = await ReadAsync(adb, token) ?? throw new IOException("这台电视没有返回屏幕灯设置。");
        var target = control.Key switch
        {
            ModeKey => current with { Mode = value },
            IlluminationKey => current with { Illumination = value - 1 },
            TemperatureKey => current with { Temperature = value },
            ColorKey => current with { Color = value },
            _ => throw new ArgumentOutOfRangeException(nameof(control))
        };
        await ApplyAsync(adb, target, token);
        return value;
    }

    internal static async Task ApplyAsync(MonitorAdb adb, ScreenLight target, CancellationToken token)
    {
        var mode = Math.Clamp(target.Mode, 0, 4);
        var illumination = Math.Clamp(target.Illumination, 0, 14);
        var temperature = Math.Clamp(target.Temperature, 0, 2);
        var color = Math.Clamp(target.Color, 0, 4);
        await adb.ShellAsync(["settings", "put", "global", ModeKey, mode.ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", IlluminationKey, illumination.ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", TemperatureKey, temperature.ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", ColorKey, color.ToString(CultureInfo.InvariantCulture)], token);
        if (await ReadAsync(adb, token) != new ScreenLight(mode, illumination, temperature, color))
            throw new IOException("电视未能保存屏幕灯设置。");

        // Saving the settings alone leaves the light where it was; this is the step that moves it.
        string[] action = mode switch
        {
            0 => ["lighting", illumination.ToString(CultureInfo.InvariantCulture), temperature.ToString(CultureInfo.InvariantCulture)],
            1 => ["ambient"],
            2 => ["solid", illumination.ToString(CultureInfo.InvariantCulture), color.ToString(CultureInfo.InvariantCulture)],
            3 => ["cycle"],
            _ => ["off"]
        };
        var result = await MonitorTool.RunAsync(adb, "LightTool", action, token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这个灯效：" + error);
    }
}
