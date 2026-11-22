using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal static class MonitorCompanion
{
    private const string Uri = "content://lightsout.monitor.control";
    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", "LightsOut.Monitor.apk");
    internal const string PackageId = "lightsout.monitor";

    internal static async Task<bool> InstalledAsync(MonitorAdb adb, CancellationToken token)
    {
        var installed = await adb.ShellAsync(["pm", "list", "packages", "--user", "current", PackageId], token);
        if (installed.Length == 0) return false;
        var packages = installed.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (packages.Any(p => !p.StartsWith("package:", StringComparison.Ordinal))) throw new IOException("未能读取显示器应用列表。");
        return packages.Contains("package:" + PackageId);
    }

    internal static async Task<int> ProtocolAsync(MonitorAdb adb, CancellationToken token)
    {
        var version = await CallAsync(adb, "version", token);
        if (!version.TryGetValue("protocol", out var protocol)) throw new IOException("已安装，组件未返回协议版本。");
        return protocol;
    }

    internal static async Task<Dictionary<string, int>> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        if (await ProtocolAsync(adb, token) != 1) throw new IOException("显示器控制组件版本不兼容。");
        var data = await CallAsync(adb, "read", token);
        // Companion 1.2 reported the stored preference under these same keys.
        if (data.GetValueOrDefault("liveHdrApi") != 1)
        {
            data.Remove("hdr");
            data.Remove("hdrWritable");
        }
        return data;
    }

    internal static async Task<int> SetHdrAsync(MonitorAdb adb, int value, CancellationToken token)
    {
        var state = await ReadAsync(adb, token);
        if (state.GetValueOrDefault("hdrActive") != 1 || !state.TryGetValue("hdr", out int current) ||
            !CanChooseHdr(state, current) || !CanChooseHdr(state, value))
            throw new IOException("当前显示器无法直接切换 HDR 色调映射。");
        var result = await CallAsync(adb, "setHdr", token, value);
        if (result.GetValueOrDefault("liveHdrApi") != 1 || !result.TryGetValue("hdr", out int actual) || actual != value ||
            !result.TryGetValue("hdrRaw", out int raw))
            throw new IOException("电视未确认 HDR 色调映射已切换。");

        // The native picture control and the remembered menu position use different IDs.
        const string configKey = "picture_hdr_tone_mapping";
        string configId = raw.ToString(CultureInfo.InvariantCulture);
        string menuId = actual.ToString(CultureInfo.InvariantCulture);
        var stored = await adb.ShellAsync(["settings", "put", "global", configKey, configId, "&&",
            "settings", "put", "global", PictureSettings.HdrTone.Key, menuId, "&&",
            "settings", "get", "global", configKey, "&&", "settings", "get", "global", PictureSettings.HdrTone.Key], token);
        if (!stored.Split('\n', StringSplitOptions.TrimEntries).SequenceEqual([configId, menuId]))
            throw new IOException("HDR 已切换，电视未能保存这个档位。");
        var confirmed = await CallAsync(adb, "read", token);
        if (confirmed.GetValueOrDefault("liveHdrApi") != 1 || confirmed.GetValueOrDefault("hdr", -1) != value)
            throw new IOException("电视的实时 HDR 档位已变化。");
        return actual;
    }

    internal static bool CanChooseHdr(Dictionary<string, int> state, int value) =>
        state.GetValueOrDefault("liveHdrApi") == 1 && state.GetValueOrDefault("hdrWritable") == 1 &&
        PictureSettings.HdrTone.Accepts(value) && (value != 0 || state.GetValueOrDefault("hgig") == 1);

    private static async Task<Dictionary<string, int>> CallAsync(MonitorAdb adb, string method, CancellationToken token, int? argument = null)    {
        string[] args = ["content", "call", "--uri", Uri, "--method", method];
        if (argument.HasValue) args = [.. args, "--arg", argument.Value.ToString(CultureInfo.InvariantCulture)];
        var raw = await adb.ShellAsync(args, token);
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
            else if (entry == "error=busy") throw new IOException("电视端正在处理其他操作，请稍后再试。");
            else if (method == "setHdr" && pair[0] == "error")
                throw new IOException("电视未确认 HDR 硬件档位已切换。");
            else throw new IOException("电视端组件未能读取画质设置，请刷新后重试。");
        }
        return values;
    }

    /// <summary>Reads or applies the ADB guardian and returns its status line plus recent passes.</summary>
    internal static async Task<GuardianReport> GuardianAsync(MonitorAdb adb, bool apply, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        var fields = await CallGuardianAsync(adb, apply ? "guardianNow" : "guardian", null, token);
        if (fields.TryGetValue("error", out var error)) throw new IOException("电视端组件版本较旧（" + error + "），请重新安装组件。");
        return new GuardianReport(
            fields.GetValueOrDefault("status") ?? "unknown",
            fields.GetValueOrDefault("history") ?? "",
            GuardianConfig.Parse(fields.GetValueOrDefault("config") ?? ""));
    }

    /// <summary>Changes one guardian setting and returns the configuration the display accepted.</summary>
    internal static async Task<GuardianConfig> SetGuardianAsync(MonitorAdb adb, string setting, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        var fields = await CallGuardianAsync(adb, "guardianSet", setting, token);
        if (fields.TryGetValue("error", out var error)) throw new IOException("电视端组件版本较旧（" + error + "），请重新安装组件。");
        return GuardianConfig.Parse(fields.GetValueOrDefault("status") ?? "");
    }

    private static async Task<Dictionary<string, string>> CallGuardianAsync(MonitorAdb adb, string method, string? setting, CancellationToken token)
    {
        string[] args = ["content", "call", "--uri", Uri, "--method", method];
        if (setting != null) args = [.. args, "--arg", setting];
        var raw = await adb.ShellAsync(args, token);
        const string prefix = "Result: Bundle[{";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal) || !raw.EndsWith("}]", StringComparison.Ordinal))
            throw new IOException("显示器控制组件没有返回保活状态。");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in raw[prefix.Length..^2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = entry.Split('=', 2);
            if (pair.Length == 2) fields[pair[0]] = pair[1];
        }
        return fields;
    }

    /// <summary>Status line and the most recent passes, newest last.</summary>
    internal sealed record GuardianReport(string Status, string History, GuardianConfig Config)
    {
        internal string[] Passes => History.Length == 0
            ? []
            : History.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>The display's guardian settings, as it reports them back.</summary>
    internal sealed record GuardianConfig(bool Enabled, int Interval)
    {
        internal static GuardianConfig Parse(string text)
        {
            bool enabled = true;
            int interval = 120;
            foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                if (pair.Length != 2) continue;
                if (pair[0] == "enabled") enabled = pair[1] != "0";
                else if (pair[0] == "interval" && int.TryParse(pair[1], out var seconds)) interval = seconds;
            }
            return new GuardianConfig(enabled, interval);
        }
    }
}
