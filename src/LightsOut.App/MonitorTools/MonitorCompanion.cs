using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal static class MonitorCompanion
{
    private const string Uri = "content://lightsout.monitor.control";
    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", "LightsOut.Monitor.apk");
    internal static readonly PictureControl Mode = new("灯光模式", "atmosphere_light_switcher_pm2", 0, 4,
        [(0,"照明"), (1,"屏幕同色"), (2,"纯色"), (3,"颜色循环"), (4,"关闭")]);
    internal static readonly PictureControl Brightness = new("灯光亮度", "atmosphere_light_illumination", 0, 14);
    internal static readonly PictureControl Temperature = new("照明色温", "atmosphere_light_color_temp", 0, 2,
        [(0,"2700 K"), (1,"4000 K"), (2,"6500 K")]);
    internal static readonly PictureControl Color = new("灯光颜色", "atmosphere_light_color_value", 0, 4,
        [(0,"冰蓝"), (1,"流金"), (2,"天青"), (3,"草地"), (4,"日落")]);

    internal static async Task<int?> ProtocolAsync(MonitorAdb adb, CancellationToken token)
    {
        var installed = await adb.ShellAsync(["pm", "list", "packages", "lightsout.monitor"], token);
        if (installed.Length == 0) return null;
        var packages = installed.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (packages.Any(p => !p.StartsWith("package:", StringComparison.Ordinal))) throw new IOException("未能读取显示器应用列表。");
        if (!packages.Contains("package:lightsout.monitor")) return null;
        var version = await CallAsync(adb, "version", token);
        if (!version.TryGetValue("protocol", out var protocol)) throw new IOException("已安装，组件未返回协议版本。");
        return protocol;
    }

    internal static async Task<Dictionary<string, int>> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        var protocol = await ProtocolAsync(adb, token) ?? throw new FileNotFoundException("显示器尚未安装直调组件。");
        if (protocol != 1) throw new IOException("显示器控制组件版本不兼容。");
        return await CallAsync(adb, "read", token);
    }

    private static async Task<Dictionary<string, int>> CallAsync(MonitorAdb adb, string method, CancellationToken token)
    {
        var raw = await adb.ShellAsync(["content", "call", "--uri", Uri, "--method", method], token);
        const string prefix = "Result: Bundle[{";
        if (raw == "Result: Bundle[{}]") return [];
        if (!raw.StartsWith(prefix, StringComparison.Ordinal) || !raw.EndsWith("}]", StringComparison.Ordinal))
            throw new IOException("显示器控制组件没有返回数据。");
        var values = new Dictionary<string, int>();
        foreach (var entry in raw[prefix.Length..^2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = entry.Split('=', 2);
            if (pair.Length == 2 && int.TryParse(pair[1], CultureInfo.InvariantCulture, out var value))
                values[pair[0]] = value;
            else throw new IOException("固件未接受控制请求。" + (pair[0] == "error" ? " " + pair.ElementAtOrDefault(1) : ""));
        }
        return values;
    }

    internal static async Task<int> SetLampAsync(MonitorAdb adb, PictureControl field, int value, CancellationToken token)
    {
        var fields = new[] { Mode, Brightness, Temperature, Color };
        if (!fields.Contains(field) || !field.Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if ((await CallAsync(adb, "read", token)).GetValueOrDefault("pm2Light") != 1)
            throw new IOException("当前设备没有返回屏幕灯控制接口。");
        var before = await PictureSettings.ReadAsync(adb, fields, token);
        if (!before.TryGetValue(field.Key, out var original) || !before.TryGetValue(Mode.Key, out var mode) ||
            (field == Temperature && mode != 0) || (field == Color && mode != 2) ||
            (field == Brightness && mode is not (0 or 2)))
            throw new IOException("灯光模式已变化，请刷新后再调节。");
        if (original == value) return value;
        try
        {
            var actual = await PictureSettings.WriteAsync(adb, field, value, token);
            if (actual != value) throw new IOException("显示器回读的灯光设置与所选值不同。");
            if ((await CallAsync(adb, "applyLight", token)).GetValueOrDefault("submitted") != 1)
                throw new IOException("固件没有确认收到灯光命令。");
            return actual;
        }
        catch (IOException) when (!token.IsCancellationRequested)
        {
            // Restore only our own setting if it is still the last value written.
            var now = await PictureSettings.ReadAsync(adb, [field], token);
            if (now.TryGetValue(field.Key, out var actual) && actual == value)
            {
                await PictureSettings.WriteAsync(adb, field, original, token);
                await CallAsync(adb, "applyLight", token);
            }
            throw;
        }
    }
}
