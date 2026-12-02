using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record HdrReading(int? Raw, int? Attribute, int Menu, bool InScene)
{
    internal bool Confirmed => Menu >= 0;
}

/// <summary>
/// Drives the television's HDR tone mapping through the same vendor endpoints its own
/// settings app uses. A small tool launched by TvService performs the read and the write;
/// this class reports what the panel confirmed.
/// </summary>
internal static class MonitorHdr
{
    private const string ConfigKey = "picture_hdr_tone_mapping";
    private const string RefreshAction = "com.xiaomi.mitv.action.PIC_MODE_CHANGED";

    // MTK stores its own IDs; the Xiaomi menu remembers a different index for the same choice.
    private static readonly (int Raw, int Menu)[] Tones = [(5, 0), (0, 1), (2, 2), (1, 3)];

    internal static async Task<HdrReading> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "HdrToneTool", ["read"], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视未返回 HDR 档位：" + error);
        int raw = MonitorTool.Value(result, "config");
        if (raw < 0) throw new IOException("电视未返回 HDR 档位。");
        return new(raw, MonitorTool.Value(result, "attr"), MenuOf(raw), await InSceneAsync(adb, token));
    }

    internal static async Task<int> SetAsync(MonitorAdb adb, int menu, CancellationToken token)
    {
        if (RawOf(menu) is not int raw) throw new ArgumentOutOfRangeException(nameof(menu));
        var result = await MonitorTool.RunAsync(adb, "HdrToneTool", ["set", raw.ToString(CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这个 HDR 档位：" + error);
        if (MonitorTool.Value(result, "config") != raw) throw new IOException("电视未确认 HDR 硬件档位已切换。");

        // Keep the firmware's own stored pair in step so its menu shows the same choice.
        await adb.ShellAsync(["settings", "put", "global", ConfigKey, raw.ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", PictureSettings.HdrTone.Key, menu.ToString(CultureInfo.InvariantCulture)], token);
        await adb.ShellAsync(["am", "broadcast", "-a", RefreshAction, "--ei", "picmode", "7"], token);

        var confirmed = await MonitorTool.RunAsync(adb, "HdrToneTool", ["read"], token);
        if (MonitorTool.Value(confirmed, "config") != raw) throw new IOException("电视的实时 HDR 档位已变化。");
        return MenuOf(raw);
    }

    // 上游 display_features.py 用画面模式集合判断 HDR（HDR_TONE_MAPPING_PICTURE_MODES，含 18），
    // 但这台固件（MiTV-MFFU1 / OS3.0.120.0）的 18 号在 SDR 和 HDR 下都会出现——开 FreeSync 是 18，
    // 开 Windows HDR 也是 18，单看编号分不出来。所以主判据改用上游 windows.py 的 DXGI 思路
    // （Windows 是否在输出 HDR），模式集合只在读不到 Windows 状态时兜底。
    // 这台固件 SDR 和 HDR 共用 18/16/17，编号本身分不出信号，所以集合里不再包含它们，
    // 只在 Windows 状态读不到时用来兜底「电视接了主机、电脑这边是 SDR」的情况。
    private static readonly HashSet<int> HdrScenes =
        [11, 12, 13, 15, 19, 22, 23, 29, 30, 31, 32, 33, 39, 40, 41, 42, 43, 44, 76];

    // 真正只会在 HDR 信号下出现的场景。
    private static readonly HashSet<int> HdrOnlyScenes =
        [11, 12, 13, 15, 19, 22, 23, 29, 30, 31, 32, 33, 39, 40, 41, 42, 43, 44, 76];

    private static async Task<bool> InSceneAsync(MonitorAdb adb, CancellationToken token)
    {
        bool? windows = WindowsHdrState.TryRead();
        if (windows == true) return true;
        var text = (await adb.ShellAsync(["settings", "get", "global", "picture_mode"], token)).Trim();
        if (!int.TryParse(text, CultureInfo.InvariantCulture, out var mode)) return false;
        // Windows 明确是 SDR 时，只有固件自己的 HDR 专属场景才算数，18 号不再参与。
        return (windows == false ? HdrOnlyScenes : HdrScenes).Contains(mode);
    }

    private static int? RawOf(int menu) => Tones.Any(t => t.Menu == menu) ? Tones.First(t => t.Menu == menu).Raw : null;

    private static int MenuOf(int raw) => Tones.Any(t => t.Raw == raw) ? Tones.First(t => t.Raw == raw).Menu : -1;
}
