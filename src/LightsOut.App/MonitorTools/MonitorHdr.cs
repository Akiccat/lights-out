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

    private static async Task<bool> InSceneAsync(MonitorAdb adb, CancellationToken token)
    {
        var text = (await adb.ShellAsync(["settings", "get", "global", "picture_mode"], token)).Trim();
        if (!int.TryParse(text, CultureInfo.InvariantCulture, out var mode)) return false;
        return (mode >= 15 && mode <= 19) || (mode >= 25 && mode <= 34) || mode == 76;
    }

    private static int? RawOf(int menu) => Tones.Any(t => t.Menu == menu) ? Tones.First(t => t.Menu == menu).Raw : null;

    private static int MenuOf(int raw) => Tones.Any(t => t.Raw == raw) ? Tones.First(t => t.Raw == raw).Menu : -1;
}
