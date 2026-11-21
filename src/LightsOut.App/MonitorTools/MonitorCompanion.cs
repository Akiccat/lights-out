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
        return await CallAsync(adb, "read", token);
    }

    internal static async Task<int> SetHdrAsync(MonitorAdb adb, int value, CancellationToken token)
    {
        var result = await CallAsync(adb, "setHdr", token, value);
        if (!result.TryGetValue("hdr", out int actual) || actual != value)
            throw new IOException("电视未确认 HDR 色调映射已切换，请刷新后查看。");
        // The native menu also remembers the confirmed Xiaomi menu ID in this key.
        await adb.ShellAsync(["settings", "put", "global", PictureSettings.HdrTone.Key, actual.ToString(CultureInfo.InvariantCulture)], token);
        return actual;
    }

    private static async Task<Dictionary<string, int>> CallAsync(MonitorAdb adb, string method, CancellationToken token, int? argument = null)
    {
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
            else throw new IOException("固件未接受控制请求。" + (pair[0] == "error" ? " " + pair.ElementAtOrDefault(1) : ""));
        }
        return values;
    }
}
