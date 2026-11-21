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
        if (data.ContainsKey("hdr") && await adb.ShellAsync(["getprop", "ro.product.name"], token) == "beekeeper")
            data["hdrPreference"] = 1;
        return data;
    }

    internal static async Task<int> SetHdrAsync(MonitorAdb adb, int value, CancellationToken token)
    {
        var state = await ReadAsync(adb, token);
        if (state.GetValueOrDefault("hdrActive") != 1 || !state.TryGetValue("hdr", out int current) ||
            !CanChooseHdr(state, current) || !CanChooseHdr(state, value))
            throw new IOException("当前输入不支持从电脑选择这个 HDR 档位，请在电视画质设置中选择。");
        if (state.GetValueOrDefault("hdrPreference") == 1)
            return await SaveHdrPreferenceAsync(adb, current, value, token);

        var result = await CallAsync(adb, "setHdr", token, value);
        if (!result.TryGetValue("hdr", out int actual) || actual != value)
            throw new IOException("电视未确认 HDR 色调映射已切换，请刷新后查看。");
        // The native menu also remembers the confirmed Xiaomi menu ID in this key.
        await adb.ShellAsync(["settings", "put", "global", PictureSettings.HdrTone.Key, actual.ToString(CultureInfo.InvariantCulture)], token);
        return actual;
    }

    internal static bool CanChooseHdr(Dictionary<string, int> state, int value) =>
        state.GetValueOrDefault("hdrWritable") == 1 && PictureSettings.HdrTone.Accepts(value) &&
        (value != 0 || (state.GetValueOrDefault("hgig") == 1 && state.GetValueOrDefault("hdrPreference") != 1));

    private const string HdrRawKey = "picture_hdr_tone_mapping";

    // The Xiaomi menu uses different numbers from the MTK picture setting.
    private static int StoredTone(int menu) => menu switch
    {
        1 => 0, 2 => 2, 3 => 1, _ => throw new ArgumentOutOfRangeException(nameof(menu))
    };

    private sealed record HdrPreference(int Scene, int Raw, int? Remembered);

    private static async Task<HdrPreference> ReadPreferenceAsync(MonitorAdb adb, CancellationToken token)
    {
        var lines = (await adb.ShellAsync(["settings", "get", "global", "picture_mode", "&&",
            "settings", "get", "global", HdrRawKey, "&&", "settings", "get", "global", PictureSettings.HdrTone.Key], token))
            .Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Length != 3 || !int.TryParse(lines[0], out int scene) || !int.TryParse(lines[1], out int raw) ||
            (lines[2] != "null" && !int.TryParse(lines[2], out _)))
            throw new IOException("无法读取电视的 HDR 设置。");
        return new(scene, raw, lines[2] == "null" ? null : int.Parse(lines[2], CultureInfo.InvariantCulture));
    }

    private static Task<string> WriteSettingAsync(MonitorAdb adb, string key, int? value, CancellationToken token) =>
        adb.ShellAsync(value is int number ? ["settings", "put", "global", key, number.ToString(CultureInfo.InvariantCulture)]
            : ["settings", "delete", "global", key], token);

    private static async Task<int> SaveHdrPreferenceAsync(MonitorAdb adb, int current, int target, CancellationToken token)
    {
        var device = adb.Device;
        var before = await ReadPreferenceAsync(adb, token);
        if (before.Raw != StoredTone(current) || (before.Scene is not (>= 15 and <= 19 or >= 25 and <= 34 or 76)))
            throw new IOException("电视画面模式已变化，请刷新后重新选择。");

        int raw = StoredTone(target);
        bool rawAttempted = false, menuAttempted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (before.Raw != raw)
            {
                rawAttempted = true;
                await WriteSettingAsync(adb, HdrRawKey, raw, token);
            }
            var pending = await ReadPreferenceAsync(adb, token);
            if (pending.Scene != before.Scene || pending.Raw != raw || pending.Remembered != before.Remembered)
                throw new IOException("电视的 HDR 设置已变化，请刷新后重试。");
            if (pending.Remembered != target)
            {
                menuAttempted = true;
                await WriteSettingAsync(adb, PictureSettings.HdrTone.Key, target, token);
            }
            var saved = await ReadPreferenceAsync(adb, token);
            var reported = await CallAsync(adb, "read", token);
            if (saved != new HdrPreference(before.Scene, raw, target) || reported.GetValueOrDefault("hdr", -1) != target)
                throw new IOException("电视未确认保存所选 HDR 档位。");
            return target;
        }
        catch (Exception ex) when (rawAttempted || menuAttempted)
        {
            try
            {
                if (adb.Device != device) throw new IOException("显示器连接已变化。");
                var pending = await ReadPreferenceAsync(adb, CancellationToken.None);
                if (pending.Scene == before.Scene)
                {
                    if (menuAttempted && pending.Remembered == target)
                        await WriteSettingAsync(adb, PictureSettings.HdrTone.Key, before.Remembered, CancellationToken.None);
                    if (rawAttempted && pending.Raw == raw)
                        await WriteSettingAsync(adb, HdrRawKey, before.Raw, CancellationToken.None);
                }
            }
            catch (Exception rollback) when (rollback is IOException or TimeoutException or ObjectDisposedException)
            {
                throw new IOException("HDR 保存中断，无法核对恢复结果。请重新连接并刷新画质页。", ex);
            }
            throw;
        }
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
            else if (method == "setHdr" && pair[0] == "error")
                throw new IOException("电视拒绝了组件的 HDR 切换请求，请在电视画质设置中选择。");
            else throw new IOException("电视端组件未能读取画质设置，请刷新后重试。");
        }
        return values;
    }
}
