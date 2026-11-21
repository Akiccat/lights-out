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
    internal const string Backlight = "picture_backlight";
    private const string BacklightJni = "g_disp__disp_back_light";
    internal static readonly PictureControl HdrTone = new("HDR 色调映射", "settings_display_hdr_color_tone", 0, 3,
        [(0, "HGiG"), (1, "层次"), (2, "动态"), (3, "明亮")]);
    // These two have no settings listener: only the native key moves the panel.
    internal static readonly PictureControl Response = new("灰阶响应时间", "picture_response_time", 1, 3,
        [(1, "普通"), (2, "快速"), (3, "高速")]);
    internal static readonly PictureControl Gamut = new("色域", "tv_picture_advanced_video_color_space", 0, 7,
        [(0, "自动"), (3, "sRGB"), (6, "DCI-P3"), (4, "AdobeRGB"), (5, "BT2020"), (7, "BT709")]);
    private static readonly Dictionary<string, string> NativeKeys = new(StringComparer.Ordinal)
    {
        [Response.Key] = "g_video__vid_od_response_time",
        [Gamut.Key] = "g_video__vid_gamut_mapping_mode"
    };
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
                var reading = await MonitorHdr.ReadAsync(adb, token);
                if (reading.Confirmed) values[HdrTone.Key] = reading.Menu;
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
        if (control.Key == HdrTone.Key) return await MonitorHdr.SetAsync(adb, value, token);
        if (MonitorLight.IsLightKey(control.Key)) return await MonitorLight.WriteAsync(adb, control, value, token);
        if (NativeKeys.TryGetValue(control.Key, out var native)) return await WriteNativeAsync(adb, control, native, value, token);
        if (ColorGain.Any(field => field.Key == control.Key)) return await WriteColorGainsAsync(adb, control, value, token);
        if (control.Key == Backlight) return await WriteBacklightAsync(adb, control, value, token);
        if (!(await ReadAsync(adb, [control], token)).ContainsKey(control.Key) &&
            !(control.AllowFirstSelection && (await adb.ObservedSettingsAsync(token)).Contains(control.Key)))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }

    /// <summary>
    /// Writes one native panel value, mirrors the stored settings and refreshes the picture
    /// engine the same way the television's own menu does.
    /// </summary>
    private static async Task<int> WriteNativeAsync(MonitorAdb adb, PictureControl control, string native, int value, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "PictureTool",
            ["set", native, value.ToString(CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这项设置：" + error);
        int applied = MonitorTool.Value(result, "applied");
        if (applied != value) throw new IOException("电视未确认这项设置。");

        List<string> put = ["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)];
        if (control.Key == Gamut.Key)
            put.AddRange(["&&", "settings", "put", "global", "tv_picture_video_color_space",
                value.ToString(CultureInfo.InvariantCulture)]);
        await adb.ShellAsync([.. put], token);
        await adb.ShellAsync(["am", "broadcast", "-a", "com.xiaomi.mitv.action.PIC_MODE_CHANGED", "--ei", "picmode", "7"], token);
        return applied;
    }

    /// <summary>
    /// The three white-balance channels are committed together. Writing them one by one lets
    /// the firmware restore the untouched channels to their default.
    /// </summary>
    private static async Task<int> WriteColorGainsAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        if (await adb.ShellAsync(["settings", "get", "global", "picture_color_temperature"], token) !=
            CustomTemperature.ToString(CultureInfo.InvariantCulture))
            throw new IOException("请先将色温设为自定义，再调节 RGB 增益。");
        int channel = Array.FindIndex(ColorGain, field => field.Key == control.Key);
        var gains = new int[ColorGain.Length];
        int[] others = [.. Enumerable.Range(0, ColorGain.Length).Where(index => index != channel)];
        var stored = await adb.ShellAsync(["settings", "get", "global", ColorGain[others[0]].Key,
            "&&", "settings", "get", "global", ColorGain[others[1]].Key], token);
        var lines = stored.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 2) throw new IOException("当前固件没有返回 RGB 增益，请从屏上菜单调节。");
        for (int index = 0; index < others.Length; index++)
            if (!int.TryParse(lines[index], CultureInfo.InvariantCulture, out gains[others[index]]))
                throw new IOException("当前固件没有返回 RGB 增益，请从屏上菜单调节。");
        gains[channel] = value;

        // Commit the three channels through the factory API; firmware without it falls back to
        // the stored settings and the readback below reports the truth either way.
        try
        {
            var result = await MonitorTool.RunAsync(adb, "PictureTool", ["colorGains",
                gains[0].ToString(CultureInfo.InvariantCulture), gains[1].ToString(CultureInfo.InvariantCulture),
                gains[2].ToString(CultureInfo.InvariantCulture)], token);
            if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受 RGB 增益：" + error);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { /* Stored settings below still apply. */ }
        await adb.ShellAsync(["settings", "put", "global", ColorGain[0].Key, gains[0].ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", ColorGain[1].Key, gains[1].ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", ColorGain[2].Key, gains[2].ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }

    /// <summary>Large backlight jumps make the panel overshoot, so the value is walked there.</summary>
    private static async Task<int> WriteBacklightAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        if (!(await ReadAsync(adb, [control], token)).ContainsKey(control.Key))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        var stored = (await adb.ShellAsync(["settings", "get", "global", control.Key], token)).Trim();
        int current = int.TryParse(stored, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 0, 100) : value;
        int step = Math.Max(1, (int)Math.Ceiling(Math.Abs(value - current) / 12.0));
        try
        {
            await MonitorTool.RunAsync(adb, "PictureTool", ["ramp", BacklightJni,
                current.ToString(CultureInfo.InvariantCulture), value.ToString(CultureInfo.InvariantCulture),
                step.ToString(CultureInfo.InvariantCulture), "12"], token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { /* One step below is enough. */ }
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : value;
    }
}
