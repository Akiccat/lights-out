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
        if (!ResidentEntries.Contains(entry)) throw new ArgumentException("不支持的显示器工具。", nameof(entry));
        await EnsureAsync(adb, token);
        var device = adb.Device ?? throw new IOException("请先连接显示器。");
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            if (!await EnsureResidentAsync(adb, device, startup.Token))
                throw new IOException("电视工具未就绪，本次操作已停止。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("等待电视工具就绪超时，本次操作已停止。"); }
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
        for (int attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(attempt switch { 0 => 250, 1 => 500, 2 => 1000, _ => 2000 }, token);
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

    /// <summary>
    /// Checks whether the panel tool already sits in the television's cache directory. Reading
    /// that directory needs the system identity, so the probe runs through TvService as well.
    /// </summary>
    internal static async Task<bool?> DeployedAsync(MonitorAdb adb, CancellationToken token)
    {
        if (adb.Device is null) return null;
        string probe = RemoteDirectory + "/deploy.txt";
        try
        {
            await adb.ShellAsync(["mkdir", "-p", RemoteDirectory], token);
            await adb.ShellAsync(["rm", "-f", probe], token);
            // 重定向必须贴在路径后面；带 2>&1 会被 TvService 的字符串解析吞掉，导致探测永远为空。
            await adb.ShellAsync([TvService(["ls", CacheJar + ">" + probe])], token);
            await Task.Delay(900, token);
            var text = (await adb.ShellAsync(["cat", probe], token)).Trim();
            return text.Contains(LocalName, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { return null; }
    }

    /// <summary>
    /// Pushes the panel tool again and drops the resident helper, so the next operation starts
    /// from the freshly deployed file. A factory reset wipes the cache directory, which is the
    /// main reason this needs to be doable by hand.
    /// </summary>
    internal static async Task RedeployAsync(MonitorAdb adb, CancellationToken token)
    {
        await StopResidentAsync(adb, token);
        adb.PanelToolDeployed = false;
        await EnsureAsync(adb, token);
    }

    /// <summary>
    /// Stops the resident tool, so nothing keeps running on the television after a session.
    ///
    /// The forward is established first even when this session never made one. A daemon left over
    /// from an earlier run is still listening on the television and still serving the classes it
    /// loaded then, so reusing it would quietly keep the old tool alive after the jar on disk was
    /// replaced. Setting the forward up costs one command; a daemon that is not there only costs
    /// one refused connect.
    /// </summary>
    internal static async Task StopResidentAsync(MonitorAdb adb, CancellationToken token)
    {
        var device = adb.Device;
        if (device is null) return;
        string forward = "tcp:" + DaemonPort.ToString(CultureInfo.InvariantCulture);
        try { await adb.AdbAsync(["-s", device, "forward", forward, forward], token); }
        catch (IOException) { }
        try { await SendAsync(["stop"], token); }
        catch (Exception ex) when (Transient(ex, token)) { }
        adb.PanelResident = false;
        try { await adb.AdbAsync(["-s", device, "forward", "--remove", forward], token); }
        catch (IOException) { }
        adb.PanelForwarded = false;
    }

    internal static int Value(Dictionary<string, string> result, string key, int fallback = -1) =>
        result.TryGetValue(key, out var text) && int.TryParse(text, CultureInfo.InvariantCulture, out var value) ? value : fallback;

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
