using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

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
    private const string DaemonReady = RemoteDirectory + "/daemon.txt";
    private const int DaemonPort = 39321;
    private static readonly HashSet<string> ResidentEntries =
        new(StringComparer.Ordinal) { "PictureTool", "HdrToneTool", "LightTool", "SoundTool" };

    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", LocalName);

    /// <summary>Runs an entry class with the given arguments and returns its key/value result.</summary>
    internal static async Task<Dictionary<string, string>> RunAsync(MonitorAdb adb, string entry, string[] arguments, CancellationToken token)
    {
        await EnsureAsync(adb, token);
        if (ResidentEntries.Contains(entry) && await TryResidentAsync(adb, entry, arguments, token) is { } reply) return reply;
        return await SpawnAsync(adb, entry, arguments, token);
    }

    /// <summary>
    /// The picture service counts its clients: after a handful of short-lived ones it stops
    /// answering, so the tool is kept running and fed over an adb port forward. Anything the
    /// resident process cannot serve falls back to one process per call.
    /// </summary>
    private static async Task<Dictionary<string, string>?> TryResidentAsync(MonitorAdb adb, string entry, string[] arguments, CancellationToken token)
    {
        var device = adb.Device;
        if (device is null) return null;
        try
        {
            if (!await EnsureResidentAsync(adb, device, token)) return null;
        }
        catch (Exception ex) when (Transient(ex, token)) { return null; }
        try
        {
            var result = await SendAsync([entry, .. arguments], token);
            adb.PanelResident = result.GetValueOrDefault("resident") != "stopped";
            return result;
        }
        catch (Exception ex) when (Transient(ex, token))
        {
            // A lost reply does not tell us whether a write has already taken effect.
            adb.PanelResident = false;
            throw new IOException("电视没有确认本次操作，请刷新并核对当前值。", ex);
        }
    }

    private static async Task<bool> EnsureResidentAsync(MonitorAdb adb, string device, CancellationToken token)
    {
        if (adb.PanelResident) return true;
        string forward = "tcp:" + DaemonPort.ToString(CultureInfo.InvariantCulture);
        try { await adb.AdbAsync(["-s", device, "forward", forward, forward], token); }
        catch (IOException) { return false; }
        adb.PanelForwarded = true;
        if (await PingAsync(token)) { adb.PanelResident = true; return true; }

        await adb.ShellAsync(["rm", "-f", DaemonReady], token);
        List<string> parts = ["CLASSPATH=" + CacheJar, "/system/bin/app_process", CacheDirectory,
            "PictureTool", "daemon", DaemonPort.ToString(CultureInfo.InvariantCulture), DaemonReady];
        await adb.ShellAsync([TvService([.. parts])], token);
        for (int attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(attempt < 2 ? 250 : 1000, token);
            string text;
            try { text = (await adb.ShellAsync(["cat", DaemonReady], token)).Trim(); }
            catch (IOException) { text = ""; }
            if (!text.StartsWith("ready", StringComparison.Ordinal)) continue;
            if (await PingAsync(token)) { adb.PanelResident = true; return true; }
            break;
        }
        return false;
    }

    private static async Task<bool> PingAsync(CancellationToken token)
    {
        try
        {
            var reply = await SendAsync(["PictureTool", "ping"], token);
            return reply.TryGetValue("pong", out var value) && value == "1";
        }
        catch (Exception ex) when (Transient(ex, token))
        {
            return false;
        }
    }

    private static async Task<Dictionary<string, string>> SendAsync(string[] words, CancellationToken token)
    {
        using var client = new TcpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        await client.ConnectAsync(IPAddress.Loopback, DaemonPort, limit.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(string.Join(' ', words) + "\n"), limit.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var reply = new StringBuilder();
        var buffer = new char[512];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), limit.Token)) > 0)
        {
            var end = Array.IndexOf(buffer, '\n', 0, count);
            reply.Append(buffer, 0, end < 0 ? count : end);
            if (reply.Length > 16 * 1024) throw new IOException("电视返回的结果过长。");
            if (end < 0) continue;
            var line = reply.ToString().TrimEnd('\r');
            if (!line.Contains('=')) throw new IOException(line);
            return Parse(line);
        }
        throw new IOException("电视没有返回完整结果。");
    }

    /// <summary>Stops the resident tool, so nothing keeps running on the television after a session.</summary>
    internal static async Task StopResidentAsync(MonitorAdb adb, CancellationToken token)
    {
        var device = adb.Device;
        if (device is null || !adb.PanelForwarded) return;
        try { await SendAsync(["stop"], token); }
        catch (Exception ex) when (Transient(ex, token)) { }
        adb.PanelResident = false;
        try { await adb.AdbAsync(["-s", device, "forward", "--remove", "tcp:" + DaemonPort.ToString(CultureInfo.InvariantCulture)], token); }
        catch (IOException) { }
    }

    internal static int Value(Dictionary<string, string> result, string key, int fallback = -1) =>
        result.TryGetValue(key, out var text) && int.TryParse(text, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static async Task<Dictionary<string, string>> SpawnAsync(MonitorAdb adb, string entry, string[] arguments, CancellationToken token)
    {
        var result = RemoteDirectory + "/" + entry + ".txt";
        await adb.ShellAsync(["rm", "-f", result], token);
        List<string> parts = ["CLASSPATH=" + CacheJar, "/system/bin/app_process", CacheDirectory, entry];
        parts.AddRange(arguments);
        parts.Add(result);
        await adb.ShellAsync([TvService([.. parts])], token);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            string text;
            try { text = (await adb.ShellAsync(["cat", result], token)).Trim(); }
            catch (IOException) { text = ""; }
            if (text.Length > 0) return Parse(text);
            if (attempt < 9) await Task.Delay(attempt < 2 ? 250 : 1000, token);
        }
        throw new IOException("电视没有返回本次操作的结果，请刷新并核对当前值。");
    }

    private static async Task EnsureAsync(MonitorAdb adb, CancellationToken token)
    {
        if (adb.Device == null) throw new IOException("请先连接显示器。");
        if (adb.PanelToolDeployed) return;
        if (!File.Exists(Package)) throw new IOException("缺少显示器控制组件，请重新安装这个版本。");
        await adb.ShellAsync(["mkdir", "-p", RemoteDirectory], token);
        await adb.PushAsync(Package, RemoteJar, token);
        await adb.ShellAsync([TvService(["cp", RemoteJar, CacheJar])], token);
        adb.PanelToolDeployed = true;
    }

    private static bool Transient(Exception ex, CancellationToken token) =>
        !token.IsCancellationRequested &&
        ex is IOException or SocketException or TimeoutException or OperationCanceledException;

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
