using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record PictureControl(string Label, string Key, int Min, int Max, (int Value, string Label)[]? Choices = null, bool RequireObserver = false, bool AllowFirstSelection = false)
{
    /// <summary>The MediaTek key that actually moves the panel, when the stored setting alone does not.</summary>
    internal string? Native { get; init; }

    /// <summary>Some switches are written with their own update flag; the menu uses 3 for most.</summary>
    internal int NativeUpdate { get; init; } = 3;

    /// <summary>Further stored keys the television keeps in step with this value.</summary>
    internal string[] Mirror { get; init; } = [];

    /// <summary>
    /// One register can carry two settings. The gamma register holds the dark-scene level in
    /// its second byte and the gamma mode in its lowest one, so reads and writes shift.
    /// </summary>
    internal int Shift { get; init; }

    internal int Decode(int raw) => Shift == 0 ? raw : (raw >> Shift) & 0xFF;

    /// <summary>The ambient light switch takes effect through its observer, so it is not refreshed.</summary>
    internal bool Refresh { get; init; } = true;

    internal bool Accepts(int value) => Choices != null ? Choices.Any(c => c.Value == value) : value >= Min && value <= Max;
}

internal static class PictureSettings
{
    // These are the stored MTK color-temperature IDs, not Xiaomi's menu indices.
    internal const int CustomTemperature = 0;
    internal const string Backlight = "picture_backlight";
    private const string BacklightJni = "g_disp__disp_back_light";
    internal const string Memc = "tv_picture_advance_video_mjc_effect";
    internal static readonly PictureControl HdrTone = new("HDR 色调映射", "settings_display_hdr_color_tone", 0, 3,
        [(0, "HGiG"), (1, "层次"), (2, "动态"), (3, "明亮")]);
    // The settings below have no listener that reaches the panel, so each one also needs its
    // native key. Reading them back from the stored value would only compare it with itself.
    internal static readonly PictureControl Response = new("灰阶响应时间", "picture_response_time", 1, 3,
        [(1, "普通"), (2, "快速"), (3, "高速")]) { Native = "g_video__vid_od_response_time" };
    // The menu lists 自动/屏本体/sRGB/Adobe/DCI-P3/BT.709/BT.2020 but keeps the values
    // {0,1,2,3,5,6,4} for them and converts each again on the way to the register, so the stored
    // numbering ends up as DCI-P3 at 6, BT.2020 at 5 and BT.709 at 7.
    internal static readonly PictureControl Gamut = new("色彩空间", "tv_picture_video_color_space", 0, 7,
        [(0, "自动"), (1, "屏本体"), (3, "sRGB"), (4, "Adobe RGB"), (6, "DCI-P3"), (7, "BT.709"), (5, "BT.2020")])
    { Mirror = ["tv_picture_advanced_video_color_space"] };
    // Black correction has no settings listener; the television writes this register next to
    // the stored key, so the key alone would sit there without moving the panel.
    internal static readonly PictureControl BlackStretch = new("黑色校正", "picture_black_stretch", 0, 3,
        [(0, "关闭"), (1, "低"), (2, "中"), (3, "高")])
    { Native = "g_video__vid_black_stretch" };
    // 暗场增强 is the television's dark-scene lift. It shares the gamma register: the level sits
    // in the second byte and the gamma mode in the lowest one, so the mode is carried over.
    internal static readonly PictureControl DarkEnhance = new("暗场增强", "picture_gamma_mode", 0, 3,
        [(0, "关闭"), (1, "低"), (2, "中"), (3, "高")])
    { Native = "g_video__vid_gamma_mode", Shift = 8 };
    internal static readonly PictureControl Gamma = new("Gamma", "picture_gamma", 0, 3,
        [(3, "偏亮"), (2, "标准"), (1, "偏暗")]);
    internal static readonly PictureControl BlueStretch = new("蓝延伸", "tv_picture_video_blue_stretch", 0, 1,
        [(0, "关闭"), (1, "开启")]);
    internal static readonly PictureControl ColorTune = new("色彩管理", "tv_picture_color_tune_enable", 0, 1,
        [(0, "关闭"), (1, "开启")]);
    private static readonly (string Key, string Label)[] TuneColors =
        [("red", "红色"), ("green", "绿色"), ("blue", "蓝色"), ("cvan", "青色"),
         ("megenta", "洋红色"), ("yellow", "黄色"), ("flesh_tone", "肤色")];
    private static readonly (string Token, string Label)[] TuneAspects =
        [("hue", "色调"), ("saturation", "饱和度"), ("brightness", "亮度")];
    public static readonly PictureControl[] ColorTuneFields =
        [.. TuneColors.SelectMany(color => TuneAspects.Select(aspect =>
            new PictureControl($"{color.Label} · {aspect.Label}",
                $"tv_picture_color_tune_{aspect.Token}_{color.Key}", 0, 100)))];
    private static readonly PictureControl[] Enhancements =
    [
        // These are applied by the television's own settings listener, so storing the value is
        // enough; each one maps to a MediaTek picture register on the other side.
        new("动态对比度", "tv_picture_video_adaptive_luma_control", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")]),
        new("局部对比度", "tv_picture_video_local_contrast_control", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")]),
        BlackStretch,
        DarkEnhance,
        Gamma,
        new("颜色增强", "tv_picture_video_auto_color", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")]),
        BlueStretch,
        new("精密细节", "tv_picture_video_precision_detail", 0, 1, [(0,"关闭"),(1,"开启")]),
        // The menu names these 强/中/弱/关闭 rather than low and high.
        new("降噪", "tv_picture_video_noise_reduction", 0, 3, [(0,"关闭"),(1,"弱"),(2,"中"),(3,"强")]),
        new("超分辨率增强", "tv_picture_video_aisr", 0, 1, [(0,"关闭"),(1,"开启")])
    ];
    public static readonly PictureControl[] Picture =
    [
        new("画面模式", "picture_mode", 0, 0, [(14,"标准"), (10,"游戏"), (9,"电影")]),
        new("背光", "picture_backlight", 0, 100, RequireObserver: true) { Native = BacklightJni },
        new("环境光感应", "tv_picture_light_sensor", 0, 1, [(0,"关闭"),(1,"开启")], true)
            { Native = "g_video__light_sensor_switch", NativeUpdate = 1, Refresh = false },
        new("分区控光", "tv_picture_video_local_dimming", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true)
            { Native = "g_video__vid_local_dimming", Mirror = ["picture_local_dimming"] },
        new("色温", "picture_color_temperature", 0, 6, [(2,"标准"),(1,"冷"),(3,"暖"),(6,"原色"),(CustomTemperature,"自定义")], true)
            { Native = "g_video__clr_temp" },
        new("运动补偿", Memc, 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true),
        new("动态清晰度", "picture_dynamic_definition", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")])
            { Native = "g_video__vid_insert_black" },
        new("黑色级别", "picture_brightness", 0, 100), new("对比度", "picture_contrast", 0, 100),
        new("饱和度", "picture_saturation", 0, 100), new("色调", "picture_hue", 0, 100),
        new("锐度", "picture_sharpness", 0, 100),
        .. Enhancements, Gamut, Response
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

    // Game scenes write motion compensation to a different register than the film and standard ones.
    private static readonly HashSet<int> GameModes = [4, 10, 13, 15, 16, 19, 25, 26, 27, 28, 29, 64, 65, 66, 67, 68];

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
                if (int.TryParse(lines[i].Trim(), CultureInfo.InvariantCulture, out var value)) values[fields[i].Key] = fields[i].Decode(value);
        return values;
    }

    public static async Task<int> WriteAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        if (!control.Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (control.Key == HdrTone.Key) return await MonitorHdr.SetAsync(adb, value, token);
        if (MonitorLight.IsLightKey(control.Key)) return await MonitorLight.WriteAsync(adb, control, value, token);
        if (control.Key == Memc) return await WriteMemcAsync(adb, value, token);
        if (control.Shift != 0) return await WritePackedAsync(adb, control, value, token);
        if (control.Key == Backlight) return await WriteBacklightAsync(adb, control, value, token);
        if (control.Native is { } native) return await WriteNativeAsync(adb, control, native, value, token);
        if (ColorGain.Any(field => field.Key == control.Key)) return await WriteColorGainsAsync(adb, control, value, token);
        if (!(await ReadAsync(adb, [control], token)).ContainsKey(control.Key) &&
            !(control.AllowFirstSelection && (await adb.ObservedSettingsAsync(token)).Contains(control.Key)))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        // A few items are stored twice: the key the settings listener watches, and the one the
        // television's own page reads back. Writing both keeps the two pages in agreement.
        if (control.Mirror.Length > 0)
        {
            List<string> put = [];
            foreach (var mirror in control.Mirror)
            {
                if (put.Count > 0) put.Add("&&");
                put.AddRange(["settings", "put", "global", mirror, value.ToString(CultureInfo.InvariantCulture)]);
            }
            await adb.ShellAsync([.. put], token);
        }
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }

    /// <summary>
    /// Writes one native panel value, mirrors the stored settings and refreshes the picture
    /// engine the same way the television's own menu does.
    /// </summary>
    private static async Task<int> WriteNativeAsync(MonitorAdb adb, PictureControl control, string native, int value, CancellationToken token)
    {
        var arguments = new List<string> { "set", native, value.ToString(CultureInfo.InvariantCulture) };
        if (control.NativeUpdate != 3) arguments.Add(control.NativeUpdate.ToString(CultureInfo.InvariantCulture));
        var result = await MonitorTool.RunAsync(adb, "PictureTool", [.. arguments], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这项设置：" + error);
        int applied = MonitorTool.Value(result, "applied");
        // A handful of native keys block on readback, so an accepted write without a confirmed
        // value still counts; a confirmed value that differs is a refusal.
        int status = MonitorTool.Value(result, "status");
        if (applied >= 0 && applied != value) throw new IOException($"电视把这项设置改成了 {applied}。");
        if (applied < 0 && status != 0) throw new IOException("电视没有接受这项设置。");

        List<string> put = ["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)];
        foreach (var mirror in control.Mirror)
            put.AddRange(["&&", "settings", "put", "global", mirror, value.ToString(CultureInfo.InvariantCulture)]);
        await adb.ShellAsync([.. put], token);
        if (control.Refresh) await RefreshPictureAsync(adb, token);
        return applied;
    }

    /// <summary>
    /// Writes one value into a register that carries another setting in its other bytes, so the
    /// neighbouring byte is read first and carried over untouched.
    /// </summary>
    private static async Task<int> WritePackedAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        var stored = await adb.ShellAsync(["settings", "get", "global", control.Key], token);
        int.TryParse(stored.Trim(), CultureInfo.InvariantCulture, out var raw);
        int packed = (raw & ~(0xFF << control.Shift)) | ((value & 0xFF) << control.Shift);
        var result = await MonitorTool.RunAsync(adb, "PictureTool",
            ["set", control.Native!, packed.ToString(CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException($"电视没有接受{control.Label}：" + error);
        int applied = MonitorTool.Value(result, "applied");
        int status = MonitorTool.Value(result, "status");
        if (applied >= 0 && applied != packed) throw new IOException($"电视把{control.Label}改成了 {control.Decode(applied)}。");
        if (applied < 0 && status != 0) throw new IOException($"电视没有接受{control.Label}。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, packed.ToString(CultureInfo.InvariantCulture)], token);
        if (control.Refresh) await RefreshPictureAsync(adb, token);
        return value;
    }

    /// <summary>
    /// Motion compensation lives in two registers: the game scenes use their own switch and
    /// remember the value separately, so both the register and the stored keys follow the scene.
    /// </summary>
    private static async Task<int> WriteMemcAsync(MonitorAdb adb, int value, CancellationToken token)
    {
        var current = await adb.ShellAsync(["settings", "get", "global", "picture_mode"], token);
        bool game = int.TryParse(current.Trim(), CultureInfo.InvariantCulture, out var mode) && GameModes.Contains(mode);
        var result = await MonitorTool.RunAsync(adb, "PictureTool",
            ["set", game ? "g_video__vid_game_mode_with_memc_switch" : "g_video__vid_mjc_effect",
                value.ToString(CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受运动补偿：" + error);
        int applied = MonitorTool.Value(result, "applied");
        int status = MonitorTool.Value(result, "status");
        if (applied >= 0 && applied != value) throw new IOException($"电视把运动补偿改成了 {applied}。");
        if (applied < 0 && status != 0) throw new IOException("电视没有接受运动补偿。");

        var text = value.ToString(CultureInfo.InvariantCulture);
        List<string> put = ["settings", "put", "global", Memc, text];
        if (game)
            put.AddRange(["&&", "settings", "put", "global", "tv_picture_game_mode_with_memc_switch", text,
                "&&", "settings", "put", "global", "tv_picture_advanced_settings_game_mode_with_memc", text]);
        put.AddRange(["&&", "settings", "put", "global", "com.xiaomi.mitv.settings.SAVE_MEMC_VALUE", text]);
        await adb.ShellAsync([.. put], token);
        await RefreshPictureAsync(adb, token);
        return applied;
    }

    /// <summary>Asks the picture engine to pick the stored values up, the way the menu does.</summary>
    internal static Task RefreshPictureAsync(MonitorAdb adb, CancellationToken token) =>
        adb.ShellAsync(["am", "broadcast", "-a", "com.xiaomi.mitv.action.PIC_MODE_CHANGED", "--ei", "picmode", "7"], token);

    /// <summary>Restores the defaults of the current picture mode.</summary>
    internal static async Task ResetModeAsync(MonitorAdb adb, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "PictureTool", ["reset"], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受恢复默认：" + error);
        await RefreshPictureAsync(adb, token);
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

        var result = await MonitorTool.RunAsync(adb, "PictureTool", ["colorGains",
            gains[0].ToString(CultureInfo.InvariantCulture), gains[1].ToString(CultureInfo.InvariantCulture),
            gains[2].ToString(CultureInfo.InvariantCulture)], token);
        if (MonitorTool.Value(result, "status") != 0) throw new IOException("电视未确认 RGB 增益，请刷新后核对。");
        await adb.ShellAsync(["settings", "put", "global", ColorGain[0].Key, gains[0].ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", ColorGain[1].Key, gains[1].ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", ColorGain[2].Key, gains[2].ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("命令已发送，设备未返回设置值。");
    }

    /// <summary>Large backlight jumps make the panel overshoot, so the value is walked there.</summary>
    private static async Task<int> WriteBacklightAsync(MonitorAdb adb, PictureControl control, int value, CancellationToken token)
    {
        var previous = await ReadAsync(adb, [control], token);
        if (!previous.TryGetValue(control.Key, out var stored))
            throw new IOException("当前固件没有返回这项设置，请从屏上菜单调节。");
        int current = Math.Clamp(stored, 0, 100);
        int step = Math.Max(1, (int)Math.Ceiling(Math.Abs(value - current) / 12.0));
        var result = await MonitorTool.RunAsync(adb, "PictureTool", ["ramp", BacklightJni,
            current.ToString(CultureInfo.InvariantCulture), value.ToString(CultureInfo.InvariantCulture),
            step.ToString(CultureInfo.InvariantCulture), "12"], token);
        if (MonitorTool.Value(result, "applied") != value) throw new IOException("电视未确认背光调整，请刷新后核对。");
        await adb.ShellAsync(["settings", "put", "global", control.Key, value.ToString(CultureInfo.InvariantCulture)], token);
        var read = await ReadAsync(adb, [control], token);
        return read.TryGetValue(control.Key, out var actual) ? actual : throw new IOException("电视未返回保存的背光值。");
    }
}
