using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record PictureControl(string Label, string Key, int Min, int Max, (int Value, string Label)[]? Choices = null, bool RequireObserver = false, bool AllowFirstSelection = false)
{
    internal bool Accepts(int value) => Choices != null ? Choices.Any(c => c.Value == value) : value >= Min && value <= Max;
}

internal static class PictureSettings
{
    // These are the stored MTK color-temperature IDs, not Xiaomi's menu indices.
    internal const int CustomTemperature = 0;
    internal static readonly PictureControl HdrTone = new("HDR 色调映射", "settings_display_hdr_color_tone", 0, 3,
        [(0, "HGiG"), (1, "层次"), (2, "动态"), (3, "明亮")]);
    public static readonly PictureControl[] Picture =
    [
        new("画面模式", "picture_mode", 0, 0, [(14,"标准"), (10,"游戏"), (9,"电影")]),
        new("背光", "picture_backlight", 0, 100, RequireObserver: true),
        new("环境光感应", "tv_picture_light_sensor", 0, 1, [(0,"关闭"),(1,"开启")], true),
        new("分区控光", "tv_picture_video_local_dimming", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true),
        new("色温", "picture_color_temperature", 0, 6, [(2,"标准"),(1,"冷"),(3,"暖"),(6,"原色"),(CustomTemperature,"自定义")], true),
        new("运动补偿", "tv_picture_advance_video_mjc_effect", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true),
        new("黑色级别", "picture_brightness", 0, 100), new("对比度", "picture_contrast", 0, 100),
        new("饱和度", "picture_saturation", 0, 100), new("色调", "picture_hue", 0, 100),
        new("锐度", "picture_sharpness", 0, 100)
    ];
    public static readonly PictureControl[] ColorGain =
    [
        new("红色增益", "picture_red_gain", 524, 1524, RequireObserver: true),
        new("绿色增益", "picture_green_gain", 524, 1524, RequireObserver: true),
        new("蓝色增益", "picture_blue_gain", 524, 1524, RequireObserver: true)
    ];
    public static readonly PictureControl[] Game =
    [
        new("准星", "front_sight_index", 0, 0, [(0,"关闭"),(1,"样式 1"),(2,"样式 2"),(3,"样式 3"),(4,"样式 4"),(5,"样式 5")], AllowFirstSelection: true),
        new("动态准星", "mt_game_dynamic_ft", 0, 0, [(0,"关闭"),(1,"开启")], AllowFirstSelection: true),
        new("狙击镜", "mt_game_scope", 0, 0, [(0,"关闭"),(1,"1.1×"),(3,"1.3×"),(5,"1.5×"),(7,"1.7×"),(10,"2.0×")], AllowFirstSelection: true),
        new("夜视", "mt_game_scope_night", 0, 0, [(0,"关闭"),(1,"开启")], AllowFirstSelection: true),
        new("帧率计数器", "monitor_menu_fps_counter", 0, 0, [(0,"关闭"),(1,"刷新率"),(2,"柱状图")]),
        new("秒表", "monitor_menu_stopwatch", 0, 0, [(0,"关闭"),(1,"开启")]),
        new("定时器", "monitor_menu_timer", 0, 0, [(0,"关闭"),(60,"1 分钟"),(300,"5 分钟"),(1800,"30 分钟"),(3600,"60 分钟")])
    ];

    public static async Task<Dictionary<string, int>> ReadAsync(MonitorAdb adb, PictureControl[] fields, CancellationToken token)
    {
        var values = new Dictionary<string, int>();
        if (fields.Any(f => f.Key == HdrTone.Key))
        {
            fields = fields.Where(f => f.Key != HdrTone.Key).ToArray();
            try
            {
                var data = await MonitorCompanion.ReadAsync(adb, token);
                if (data.GetValueOrDefault("hdrWritable") == 1 && data.TryGetValue("hdr", out int hdr) &&
                    HdrTone.Accepts(hdr) && (hdr != 0 || data.GetValueOrDefault("hgig") == 1)) values[HdrTone.Key] = hdr;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { /* Continue with the other picture settings. */ }
        }
        if (fields.Any(f => f.RequireObserver))
        {
            var watched = await adb.ObservedSettingsAsync(token);
            fields = fields.Where(f => !f.RequireObserver || watched.Contains(f.Key)).ToArray();
        }
        if (fields.Length == 0) return values;
        // Limit reads to the display fields on this page.
        var args = new List<string>();
        foreach (var field in fields)
        {
            if (args.Count > 0) args.Add("&&");
            args.AddRange(["settings", "get", "global", field.Key]);
        }
        var lines = (await adb.ShellAsync(args.ToArray(), token)).Split('\n');
        if (lines.Length == fields.Length)
            for (int i = 0; i < fields.Length; i++)
                if (int.TryParse(lines[i].Trim(), CultureInfo.InvariantCulture, out var value)) values[fields[i].Key] = value;
        return values;
    }

    public static async Task<int> WriteAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        if (!control.Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (control.Key == HdrTone.Key) return await MonitorCompanion.SetHdrAsync(adb, value, token);
        if (ColorGain.Contains(control) && await adb.ShellAsync(["settings", "get", "global", "picture_color_temperature"], token) != CustomTemperature.ToString(CultureInfo.InvariantCulture))
            throw new IOException("请先将色温设为自定义，再调节 RGB 增益。");
        if (!(await ReadAsync(adb, [control], token)).ContainsKey(control.Key) &&
            !(control.AllowFirstSelection && (await adb.ObservedSettingsAsync(token)).Contains(control.Key)))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }
}
