using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record PictureControl(string Label, string Key, int Min, int Max, (int Value, string Label)[]? Choices = null, bool RequireObserver = false, bool AllowFirstSelection = false)
{
    /// <summary>The MediaTek key that actually moves the panel, when the stored setting alone does not.</summary>
    internal string? Native { get; init; }

    /// <summary>Some switches are written with their own update flag; the menu uses 3 for most.</summary>
    internal int NativeUpdate { get; init; } = 3;

    /// <summary>
    /// The television's own menu writes this one straight to the native key and leaves the
    /// stored setting at its old value, so the native key is the only truthful read.
    /// </summary>
    internal bool NativeRead { get; init; }

    /// <summary>Further stored keys the television keeps in step with this value.</summary>
    internal string[] Mirror { get; init; } = [];

    /// <summary>The ambient light switch takes effect through its observer, so it is not refreshed.</summary>
    internal bool Refresh { get; init; } = true;

    internal bool Accepts(int value) =>
        Choices != null ? Choices.Any(c => c.Value == value)
        : value >= Min && value <= Max;
}

internal static class PictureSettings
{
    // These are the stored MTK color-temperature IDs, not Xiaomi's menu indices.
    internal const int CustomTemperature = 0;
    internal const string Backlight = "picture_backlight";
    internal const string Mode320Key = "mode_320";
    internal const string FreeSyncKey = "freesync";
    private const string InputSource = "mitv.tvplayer.hdmi.last.source";
    private const string HdmiEdid = "g_fusion_picture__hdmi_edid_version";
    private const string HdmiFreeSync = "g_video__freesync_switch";
    private const string DpEdid = "g_fusion_picture__dp_edid_version";
    private const string DpAdaptiveSync = "g_video__dp_adaptive_sync";
    private const string BacklightJni = "g_disp__disp_back_light";
    internal const string Memc = "tv_picture_advance_video_mjc_effect";
    internal static readonly PictureControl HdrTone = new("HDR 色调映射", "settings_display_hdr_color_tone", 0, 3,
        [(0, "HGiG"), (1, "层次"), (2, "动态"), (3, "明亮")]);
    // The settings below have no listener that reaches the panel, so each one also needs its
    // native key. Reading them back from the stored value would only compare it with itself.
    internal static readonly PictureControl Response = new("灰阶响应时间", "picture_response_time", 1, 3,
        [(1, "普通"), (2, "快速"), (3, "高速")]) { Native = "g_video__vid_od_response_time" };
    // Values come from the monitor's own menu, as listed by the upstream toolbox: 自动 0, sRGB 3,
    // AdobeRGB 4, DCI-P3 6, BT709 7, BT2020 5. The menu has no "屏本体" entry, so neither do we.
    // 只写设置库不够：面板跟的是 g_video__vid_gamut_mapping_mode，上游也是先写它再写两个设置键。
    internal static readonly PictureControl Gamut = new("色彩空间", "tv_picture_video_color_space", 0, 7,
        [(0, "自动"), (3, "sRGB"), (4, "AdobeRGB"), (6, "DCI-P3"), (7, "BT709"), (5, "BT2020")])
    { Native = "g_video__vid_gamut_mapping_mode", NativeRead = true, Mirror = ["tv_picture_advanced_video_color_space"] };
    // 320Hz 与 FreeSync 在 HDMI 上是同一个 EDID 枚举（1 / 3 / 5 / 6）的两位，在 DP/USB-C 上
    // 各走自己的键。取值照上游工具箱，不按菜单顺序推断。
    internal static readonly PictureControl Mode320 = new("320Hz竞技模式", Mode320Key, 0, 1,
        [(0, "关"), (1, "开")]);
    internal static readonly PictureControl FreeSync = new("FreeSync Premium Pro", FreeSyncKey, 0, 1,
        [(0, "关"), (1, "开")]);
    public static readonly PictureControl[] Picture =
    [
        // 实测：SDR 下菜单显示「标准」时 picture_mode 是 18，HDR 下同一编号显示「HDR 标准」。
        // 这台固件只有 18/16/17 一套编号，菜单按信号加前缀，上游的 9/10/14 属于另一套机型。
        // 走原生键直写：只写设置库再广播会让面板重载一次，切换时闪屏；官方菜单是直接改原生值。
        new("画面模式", "picture_mode", 0, 255,
            [(18, "标准"), (16, "游戏"), (17, "电影"), (15, "HDR 艳丽")])
            { Native = "g_video__picture_mode", Refresh = false },
        new("背光", "picture_backlight", 1, 100, RequireObserver: true) { Native = BacklightJni },
        new("自动调整亮度", "tv_picture_light_sensor", 0, 1, [(0,"关闭"),(1,"开启")], true)
            { Native = "g_video__light_sensor_switch", NativeUpdate = 1, Refresh = false },
        new("精密控光", "tv_picture_video_local_dimming", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true)
            { Native = "g_video__vid_local_dimming", NativeRead = true, Mirror = ["picture_local_dimming"] },
        new("色温", "picture_color_temperature", 0, 6, [(2,"标准"),(1,"冷色"),(3,"暖色"),(6,"原色"),(CustomTemperature,"自定义")], true)
            { Native = "g_video__clr_temp", NativeRead = true },
        new("运动补偿", Memc, 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")], true),
        new("动态清晰度", "picture_dynamic_definition", 0, 3, [(0,"关闭"),(1,"低"),(2,"中"),(3,"高")])
            { Native = "g_video__vid_insert_black" },
        new("黑色级别", "picture_brightness", 0, 100), new("对比度", "picture_contrast", 0, 100),
        new("饱和度", "picture_saturation", 0, 100), new("色调", "picture_hue", 0, 100),
        new("锐度", "picture_sharpness", 0, 100),
        Gamut, Response, Mode320, FreeSync
    ];
    public static readonly PictureControl[] ColorGain =
    [
        new("红色增益", "picture_red_gain", 524, 1524, RequireObserver: true),
        new("绿色增益", "picture_green_gain", 524, 1524, RequireObserver: true),
        new("蓝色增益", "picture_blue_gain", 524, 1524, RequireObserver: true)
    ];
    public static readonly PictureControl[] Game =
    [
        new("准星", "front_sight_index", 0, 0, [(0,"关"),(1,"1"),(2,"2"),(3,"3"),(4,"4"),(5,"5")], AllowFirstSelection: true),
        new("动态准星", "mt_game_dynamic_ft", 0, 0, [(0,"关"),(1,"开")], AllowFirstSelection: true),
        new("狙击镜", "mt_game_scope", 0, 0, [(0,"关"),(1,"1.1x"),(3,"1.3x"),(5,"1.5x"),(7,"1.7x"),(10,"2.0x")], AllowFirstSelection: true),
        new("狙击镜夜视", "mt_game_scope_night", 0, 0, [(0,"关"),(1,"开")], AllowFirstSelection: true),
        new("FPS计数器", "monitor_menu_fps_counter", 0, 0, [(0,"关"),(1,"刷新率"),(2,"柱状图")]),
        new("秒表", "monitor_menu_stopwatch", 0, 0, [(0,"关"),(1,"开")]),
        new("定时器", "monitor_menu_timer", 0, 0, [(0,"关"),(60,"1分钟"),(300,"5分钟"),(1800,"30分钟"),(3600,"60分钟")])
    ];

    // Game scenes write motion compensation to a different register than the film and standard ones.
    private static readonly HashSet<int> GameModes = [4, 10, 13, 15, 16, 19, 25, 26, 27, 28, 29, 64, 65, 66, 67, 68];

    /// <summary>
    /// 上游 core.py 的 MEMC_DISALLOWED_PICTURE_MODES：这些画面模式下运动补偿不生效
    /// （14 标准、18 HDR 标准、22 HDR 显示器，以及 30–43 的 HDR PC/游戏档和 69–73 的预设槽）。
    /// </summary>
    internal static bool SupportsMemc(int mode)
    {
        if (mode is 2 or 14 or 18 or 22) return false;
        if (mode is >= 30 and <= 43) return false;
        if (mode is >= 69 and <= 73) return false;
        return true;
    }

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
        // 320Hz 与 FreeSync 不是普通设置项，要先从 EDID 枚举反解出来，再参与常规渲染。
        if (fields.Any(f => f.Key is Mode320Key or FreeSyncKey))
        {
            fields = fields.Where(f => f.Key is not (Mode320Key or FreeSyncKey)).ToArray();
            try
            {
                if (await ReadAdaptiveAsync(adb, token) is { } adaptive)
                {
                    values[Mode320Key] = adaptive.Mode320 ? 1 : 0;
                    values[FreeSyncKey] = adaptive.FreeSync ? 1 : 0;
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { /* Leave the two rows out rather than guess. */ }
        }
        // 电视菜单只改原生键的项，设置库里的值会一直停在旧档位，必须现读原生。
        if (fields.Any(f => f.NativeRead))
        {
            foreach (var field in fields.Where(f => f.NativeRead))
            {
                try
                {
                    if (await NativeValueAsync(adb, field.Native!, token) is int raw)
                        values[field.Key] = raw;
                }
                catch (Exception ex) when (ex is IOException or TimeoutException) { }
            }
            fields = fields.Where(f => !f.NativeRead).ToArray();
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
        if (control.Key is Mode320Key or FreeSyncKey)
            return await WriteAdaptiveAsync(adb, control.Key == Mode320Key, value, token);
        if (control.Key == HdrTone.Key) return await MonitorHdr.SetAsync(adb, value, token);
        if (MonitorLight.IsLightKey(control.Key)) return await MonitorLight.WriteAsync(adb, control, value, token);
        if (control.Key == Memc) return await WriteMemcAsync(adb, value, token);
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
        // 这些键没有自己的监听器时，写设置库只是把值存下来，画质引擎不会重新取值，
        // 显示器菜单也就停在旧档位上。上游每次写设置都会补广播，这里跟上。
        await RefreshPictureAsync(adb, token);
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

    internal readonly record struct AdaptiveState(bool DisplayPort, bool Mode320, bool FreeSync);

    /// <summary>
    /// Reads the two switches the panel keeps in its EDID enumeration. HDMI packs both into a
    /// single value; DP/USB-C keeps them in two keys, so the input source decides what to read.
    /// </summary>
    internal static async Task<AdaptiveState?> ReadAdaptiveAsync(MonitorAdb adb, CancellationToken token)
    {
        if (await IsDisplayPortAsync(adb, token))
        {
            int? edid = await NativeValueAsync(adb, DpEdid, token);
            int? sync = await NativeValueAsync(adb, DpAdaptiveSync, token);
            if (edid is null && sync is null) return null;
            return new AdaptiveState(true, edid == 3, sync == 1);
        }
        int? hdmi = await NativeValueAsync(adb, HdmiEdid, token);
        int? fs = await NativeValueAsync(adb, HdmiFreeSync, token);
        if (hdmi is null && fs is null) return null;
        var (mode320, freeSync) = ParseHdmiFlags(hdmi, fs);
        return new AdaptiveState(false, mode320, freeSync);
    }

    private static async Task<bool> IsDisplayPortAsync(MonitorAdb adb, CancellationToken token) =>
        (await adb.ShellAsync(["settings", "get", "global", InputSource], token)).Trim() is "29" or "30";

    /// <summary>HDMI EDID is one of four values: 5 and 6 turn 320Hz on, 3 and 5 turn FreeSync on.</summary>
    private static (bool Mode320, bool FreeSync) ParseHdmiFlags(int? edid, int? freeSyncSwitch)
    {
        bool known = edid is 1 or 3 or 5 or 6;
        bool freeSync;
        if (known) freeSync = edid is 3 or 5;
        else freeSync = freeSyncSwitch == 3;
        return (edid is 5 or 6, freeSync);
    }

    private static int EdidFor(bool mode320, bool freeSync) => (mode320, freeSync) switch
    {
        (false, false) => 1,
        (false, true) => 3,
        (true, false) => 6,
        _ => 5
    };

    /// <summary>
    /// Switches 320Hz or FreeSync the way the panel's own menu does. On HDMI both live in the
    /// EDID, so the other switch is read first and carried over; either change re-negotiates
    /// the link, which blanks the screen for a moment.
    /// </summary>
    private static async Task<int> WriteAdaptiveAsync(MonitorAdb adb, bool mode320Change, int value, CancellationToken token)
    {
        bool on = value == 1;
        if (await IsDisplayPortAsync(adb, token))
        {
            if (mode320Change) await SetNativeAsync(adb, DpEdid, on ? 3 : 2, token);
            else await SetNativeAsync(adb, DpAdaptiveSync, on ? 1 : 0, token);
        }
        else
        {
            int? edid = await NativeValueAsync(adb, HdmiEdid, token);
            int? fs = await NativeValueAsync(adb, HdmiFreeSync, token);
            if (edid is null && fs is null)
                throw new IOException("电视没有返回 HDMI EDID 状态，请在屏上菜单里切换。");
            var (mode320, freeSync) = ParseHdmiFlags(edid, fs);
            if (mode320Change)
            {
                // FreeSync has its own register next to the EDID; the EDID bit follows it there.
                if (fs != (freeSync ? 3 : 0))
                    await SetNativeAsync(adb, HdmiFreeSync, freeSync ? 3 : 0, token);
                await SetNativeAsync(adb, HdmiEdid, EdidFor(on, freeSync), token);
            }
            else
            {
                await SetNativeAsync(adb, HdmiFreeSync, on ? 3 : 0, token);
                await SetNativeAsync(adb, HdmiEdid, EdidFor(mode320, on), token);
            }
        }
        await RefreshPictureAsync(adb, token);
        // The EDID change re-negotiates the link, so the confirmation is read after it settles.
        await Task.Delay(800, token);
        if (await ReadAdaptiveAsync(adb, token) is { } confirmed &&
            (mode320Change ? confirmed.Mode320 : confirmed.FreeSync) != on)
            throw new IOException("电视没有接受这次切换，请在屏上菜单里确认。");
        return value;
    }

    private static async Task SetNativeAsync(MonitorAdb adb, string key, int value, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "PictureTool",
            ["set", key, value.ToString(CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这次切换：" + error);
        int applied = MonitorTool.Value(result, "applied");
        if (applied >= 0 && applied != value) throw new IOException($"电视把这次切换改成了 {applied}。");
    }

    private static async Task<int?> NativeValueAsync(MonitorAdb adb, string key, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "PictureTool", ["get", key], token);
        return result.TryGetValue("value", out var text) &&
            int.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var value) ? value : null;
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
        // 电视菜单只写色温原生键时会留下旧的设置库值，所以用与界面相同的原生读取判断是否为自定义。
        var temperatureControl = Picture.Single(field => field.Key == "picture_color_temperature");
        var temperatureRead = await ReadAsync(adb, [temperatureControl], token);
        if (!temperatureRead.TryGetValue(temperatureControl.Key, out var temperature) || temperature != CustomTemperature)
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
