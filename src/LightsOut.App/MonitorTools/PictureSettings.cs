using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record PictureControl(string Label, string Key, int Min, int Max, (int Value, string Label)[]? Choices = null)
{
    internal bool Accepts(int value) => Choices != null ? Choices.Any(c => c.Value == value) : value >= Min && value <= Max;
}

internal static class PictureSettings
{
    public static readonly PictureControl[] Picture =
    [
        new("画面模式", "picture_mode", 0, 0, [(14,"标准"), (10,"游戏"), (9,"电影")]),
        new("黑色级别", "picture_brightness", 0, 100), new("对比度", "picture_contrast", 0, 100),
        new("饱和度", "picture_saturation", 0, 100), new("色调", "picture_hue", 0, 100),
        new("锐度", "picture_sharpness", 0, 100)
    ];
    public static readonly PictureControl[] Game =
    [
        new("准星", "front_sight_index", 0, 0, [(0,"关闭"),(1,"样式 1"),(2,"样式 2"),(3,"样式 3"),(4,"样式 4"),(5,"样式 5")]),
        new("动态准星", "mt_game_dynamic_ft", 0, 0, [(0,"关闭"),(1,"开启")]),
        new("狙击镜", "mt_game_scope", 0, 0, [(0,"关闭"),(1,"1.1×"),(3,"1.3×"),(5,"1.5×"),(7,"1.7×"),(10,"2.0×")]),
        new("夜视", "mt_game_scope_night", 0, 0, [(0,"关闭"),(1,"开启")]),
        new("帧率计数器", "monitor_menu_fps_counter", 0, 0, [(0,"关闭"),(1,"刷新率"),(2,"柱状图")]),
        new("秒表", "monitor_menu_stopwatch", 0, 0, [(0,"关闭"),(1,"开启")]),
        new("定时器", "monitor_menu_timer", 0, 0, [(0,"关闭"),(60,"1 分钟"),(300,"5 分钟"),(1800,"30 分钟"),(3600,"60 分钟")])
    ];

    public static async Task<Dictionary<string, int>> ReadAsync(MonitorAdb adb, PictureControl[] fields, CancellationToken token)
    {
        if (fields.Length == 0) return [];
        // Limit reads to the display fields on this page.
        var args = new List<string>();
        foreach (var field in fields)
        {
            if (args.Count > 0) args.Add("&&");
            args.AddRange(["settings", "get", "global", field.Key]);
        }
        var lines = (await adb.ShellAsync(args.ToArray(), token)).Split('\n');
        var values = new Dictionary<string, int>();
        if (lines.Length == fields.Length)
            for (int i = 0; i < fields.Length; i++)
                if (int.TryParse(lines[i].Trim(), CultureInfo.InvariantCulture, out var value)) values[fields[i].Key] = value;
        return values;
    }

    public static async Task<int> WriteAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        if (!control.Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (!(await ReadAsync(adb, [control], token)).ContainsKey(control.Key))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        if (control.Key != "picture_mode")
            await adb.ShellAsync(["am", "broadcast", "-a", "com.xiaomi.mitv.action.PIC_MODE_CHANGED", "--ei", "picmode", "7"], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }
}
