using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal sealed record HdrReading(int? Raw, int? Attribute, int Menu, bool InScene)
{
    internal bool Confirmed => Menu >= 0;
}

/// <summary>
/// Drives the television's HDR tone mapping through the same vendor endpoints its own
/// settings app uses. They are only reachable from the vendor class path, so a small tool
/// launched by TvService performs the read and the write; this class deploys that tool and
/// reports what the panel confirmed.
/// </summary>
internal static class MonitorHdr
{
    private const string LocalName = "HdrToneTool.jar";
    private const string RemoteDirectory = "/sdcard/lightsout";
    private const string RemoteJar = RemoteDirectory + "/" + LocalName;
    private const string RemoteResult = RemoteDirectory + "/hdr.txt";
    private const string CacheDirectory = "/data/data/mitv.service/cache";
    private const string CacheJar = CacheDirectory + "/" + LocalName;
    private const string ConfigKey = "picture_hdr_tone_mapping";
    private const string RefreshAction = "com.xiaomi.mitv.action.PIC_MODE_CHANGED";

    // MTK stores its own IDs; the Xiaomi menu remembers a different index for the same choice.
    private static readonly (int Raw, int Menu)[] Tones = [(5, 0), (0, 1), (2, 2), (1, 3)];
    private static readonly HashSet<string> Deployed = [];

    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", LocalName);

    internal static async Task<HdrReading> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        await EnsureAsync(adb, token);
        var result = await InvokeAsync(adb, ["read"], token);
        if (result.Error != null) throw new IOException("电视未返回 HDR 档位：" + result.Error);
        if (result.Raw is not int raw) throw new IOException("电视未返回 HDR 档位。");
        return new(raw, result.Attribute, MenuOf(raw), await InSceneAsync(adb, token));
    }

    internal static async Task<int> SetAsync(MonitorAdb adb, int menu, CancellationToken token)
    {
        if (RawOf(menu) is not int raw) throw new ArgumentOutOfRangeException(nameof(menu));
        await EnsureAsync(adb, token);
        var result = await InvokeAsync(adb, ["set", raw.ToString(CultureInfo.InvariantCulture)], token);
        if (result.Error != null) throw new IOException("电视没有接受这个 HDR 档位：" + result.Error);
        if (result.Raw != raw) throw new IOException("电视未确认 HDR 硬件档位已切换。");

        // Keep the firmware's own stored pair in step so its menu shows the same choice.
        await adb.ShellAsync(["settings", "put", "global", ConfigKey, raw.ToString(CultureInfo.InvariantCulture), "&&",
            "settings", "put", "global", PictureSettings.HdrTone.Key, menu.ToString(CultureInfo.InvariantCulture)], token);
        await adb.ShellAsync(["am", "broadcast", "-a", RefreshAction, "--ei", "picmode", "7"], token);

        var confirmed = await InvokeAsync(adb, ["read"], token);
        if (confirmed.Raw != raw) throw new IOException("电视的实时 HDR 档位已变化。");
        return MenuOf(raw);
    }

    private static async Task EnsureAsync(MonitorAdb adb, CancellationToken token)
    {
        var device = adb.Device ?? throw new IOException("请先连接显示器。");
        if (Deployed.Contains(device)) return;
        Deployed.Remove(device);
        if (!File.Exists(Package)) throw new IOException("缺少 HDR 直调组件，请重新安装这个版本。");
        await adb.ShellAsync(["mkdir", "-p", RemoteDirectory], token);
        await adb.PushAsync(Package, RemoteJar, token);
        await adb.ShellAsync([TvService(["cp", RemoteJar, CacheJar])], token);
        Deployed.Add(device);
    }

    private static async Task<(int? Raw, int? Attribute, string? Error)> InvokeAsync(MonitorAdb adb, string[] arguments, CancellationToken token)
    {
        await adb.ShellAsync(["rm", "-f", RemoteResult], token);
        List<string> parts = ["CLASSPATH=" + CacheJar, "/system/bin/app_process", CacheDirectory, "HdrToneTool"];
        parts.AddRange(arguments);
        parts.Add(RemoteResult);
        await adb.ShellAsync([TvService([.. parts])], token);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            string text;
            try { text = (await adb.ShellAsync(["cat", RemoteResult], token)).Trim(); }
            catch (IOException) { text = ""; }
            if (text.Length > 0) return Parse(text);
            await Task.Delay(200, token);
        }
        throw new IOException("电视没有返回 HDR 档位，请重试。");
    }

    private static (int? Raw, int? Attribute, string? Error) Parse(string text)
    {
        int? raw = null, attribute = null;
        string? error = null;
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = token.Split('=', 2);
            if (pair.Length != 2) continue;
            switch (pair[0])
            {
                case "config": if (int.TryParse(pair[1], CultureInfo.InvariantCulture, out var value)) raw = value; break;
                case "attr": if (int.TryParse(pair[1], CultureInfo.InvariantCulture, out var reported)) attribute = reported; break;
                case "error": error = pair[1]; break;
            }
        }
        return (raw, attribute, error);
    }

    private static async Task<bool> InSceneAsync(MonitorAdb adb, CancellationToken token)
    {
        var text = (await adb.ShellAsync(["settings", "get", "global", "picture_mode"], token)).Trim();
        if (!int.TryParse(text, CultureInfo.InvariantCulture, out var mode)) return false;
        return (mode >= 15 && mode <= 19) || (mode >= 25 && mode <= 34) || mode == 76;
    }

    private static int? RawOf(int menu) => Tones.Any(t => t.Menu == menu) ? Tones.First(t => t.Menu == menu).Raw : null;

    private static int MenuOf(int raw) => Tones.Any(t => t.Raw == raw) ? Tones.First(t => t.Raw == raw).Menu : -1;

    /// <summary>
    /// TvService splits the string on whitespace without running a shell, so the command words
    /// are separated by a literal ${IFS} that the device shell expands once it receives them.
    /// </summary>
    private static string TvService(string[] parts) =>
        "service call TvService 3 s16 \"sh -c eval" + string.Concat(parts.Select(part => "\\${IFS}" + part)) + "\"";
}
