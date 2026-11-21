using System.Globalization;

namespace LightsOut.App.MonitorTools;

/// <summary>
/// Deploys the small panel tool and runs one of its entry classes through TvService.
/// TvService executes commands with the television's own system identity, which is the only
/// way to reach the vendor panel interfaces these settings live behind.
/// </summary>
internal static class MonitorTool
{
    private const string LocalName = "PanelTool.jar";
    private const string RemoteDirectory = "/sdcard/lightsout";
    private const string RemoteJar = RemoteDirectory + "/" + LocalName;
    private const string CacheDirectory = "/data/data/mitv.service/cache";
    private const string CacheJar = CacheDirectory + "/" + LocalName;
    private static readonly HashSet<string> Deployed = [];

    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", LocalName);

    /// <summary>Runs an entry class with the given arguments and returns its key/value result.</summary>
    internal static async Task<Dictionary<string, string>> RunAsync(MonitorAdb adb, string entry, string[] arguments, CancellationToken token)
    {
        await EnsureAsync(adb, token);
        var result = RemoteDirectory + "/" + entry + ".txt";
        // The vendor picture service is single-client: a call that lands while the previous
        // process is still being reaped returns nothing. Retrying after a pause is what makes
        // consecutive writes land instead of reporting a false failure.
        for (int round = 0; round < 3; round++)
        {
            if (round > 0) await Task.Delay(TimeSpan.FromSeconds(6), token);
            await adb.ShellAsync(["rm", "-f", result], token);
            List<string> parts = ["CLASSPATH=" + CacheJar, "/system/bin/app_process", CacheDirectory, entry];
            parts.AddRange(arguments);
            parts.Add(result);
            await adb.ShellAsync([TvService([.. parts])], token);
            for (int attempt = 0; attempt < 24; attempt++)
            {
                string text;
                try { text = (await adb.ShellAsync(["cat", result], token)).Trim(); }
                catch (IOException) { text = ""; }
                if (text.Length > 0) return Parse(text);
                await Task.Delay(250, token);
            }
        }
        throw new IOException("电视的画质接口暂时没有响应，请重启电视后再试。");
    }

    internal static int Value(Dictionary<string, string> result, string key, int fallback = -1) =>
        result.TryGetValue(key, out var text) && int.TryParse(text, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static async Task EnsureAsync(MonitorAdb adb, CancellationToken token)
    {
        var device = adb.Device ?? throw new IOException("请先连接显示器。");
        if (Deployed.Contains(device)) return;
        Deployed.Remove(device);
        if (!File.Exists(Package)) throw new IOException("缺少显示器控制组件，请重新安装这个版本。");
        await adb.ShellAsync(["mkdir", "-p", RemoteDirectory], token);
        await adb.PushAsync(Package, RemoteJar, token);
        await adb.ShellAsync([TvService(["cp", RemoteJar, CacheJar])], token);
        Deployed.Add(device);
    }

    private static Dictionary<string, string> Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = token.Split('=', 2);
            if (pair.Length == 2) values[pair[0]] = pair[1];
        }
        return values;
    }

    /// <summary>
    /// TvService splits the string on whitespace without running a shell, so the command words
    /// are separated by a literal ${IFS} that the device shell expands once it receives them.
    /// </summary>
    private static string TvService(string[] parts) =>
        "service call TvService 3 s16 \"sh -c eval" + string.Concat(parts.Select(part => "\\${IFS}" + part)) + "\"";
}
