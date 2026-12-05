using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.App.MonitorTools;

internal sealed class MonitorAdb : IDisposable
{
    private static readonly string Root = Path.Combine(ProductPaths.Root, "local", "monitor");
    private static readonly string Tools = Path.Combine(Root, "platform-tools-37.0.3");
    private static readonly string Adb = Path.Combine(Tools, "adb.exe");
    private static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "Adb");
    private const string Download = "https://dl.google.com/android/repository/platform-tools_r37.0.3-win.zip";
    private const string PackageHash = "89D108360A3BF2924D3BEA837239EDACCC22FD6FF5BEFD3787C4348A9FE4F09D";
    private static readonly string[] ToolFiles =
        ["adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll", "source.properties"];
    private Process? server;
    private ChildProcessJob? job;
    private int port;
    internal bool PanelToolDeployed { get; set; }
    internal bool PanelForwarded { get; set; }
    private long? lastPanelReply;
    internal bool PanelResident
    {
        // The television releases its listener after five idle minutes.
        get => lastPanelReply is long time && Environment.TickCount64 - time < 4 * 60_000;
        set => lastPanelReply = value ? Environment.TickCount64 : null;
    }
    private HashSet<string>? observed;
    public void InvalidateCapabilities() => observed = null;

    public async Task<HashSet<string>> ObservedSettingsAsync(CancellationToken token)
    {
        if (observed != null) return observed;
        var response = await ShellAsync(["dumpsys", "content", "|", "grep", "-oE",
            "'settings/global/[a-zA-Z0-9_]+'", "|", "sort", "-u"], token);
        const string prefix = "settings/global/";
        return observed = response.Split('\n', StringSplitOptions.TrimEntries)
            .Where(s => s.StartsWith(prefix, StringComparison.Ordinal)).Select(s => s[prefix.Length..]).ToHashSet();
    }

    public string? Device { get; private set; }
    /// <summary>
    /// 显示器自己的序列号，是这台设备唯一不会变的东西。IP 由 DHCP 给、Wi-Fi 的 MAC 每次重启
    /// 都可能随机化，两者都不能用来认设备，所以重连时以序列号为准。
    /// </summary>
    public string? Serial { get; private set; }
    public static bool Installed => File.Exists(Adb);
    public static string AddressFile => Path.Combine(Root, "address.json");
    public static string IdentityFile => Path.Combine(Root, "identity.json");

    public static async Task InstallAsync(CancellationToken token)
    {
        if (Installed) return;
        Directory.CreateDirectory(Root);
        var stage = Directory.CreateDirectory(Path.Combine(Root, "install-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // 随包分发的 adb 优先：离线可用，也不必每次重装都去 Google 拉一遍。
            if (!CopyBundled(stage)) await DownloadToolsAsync(stage, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            try { Directory.Move(stage, Tools); }
            catch (IOException) when (Installed) { }
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    /// <summary>Copies the adb shipped next to the executable; false when the package is missing it.</summary>
    private static bool CopyBundled(string stage)
    {
        try
        {
            foreach (var name in ToolFiles)
                if (!File.Exists(Path.Combine(Bundled, name))) return false;
            foreach (var name in ToolFiles)
                File.Copy(Path.Combine(Bundled, name), Path.Combine(stage, name), true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task DownloadToolsAsync(string stage, CancellationToken token)
    {
        const int maxBytes = 16 * 1024 * 1024;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var http = new HttpClient();
        using var response = await http.GetAsync(Download, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("连接组件下载过大。");
        using var archiveFile = new FileStream(Path.Combine(stage, "download.zip"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var source = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await source.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
        {
            if (archiveFile.Position + count > maxBytes) throw new InvalidDataException("连接组件下载过大。");
            hash.AppendData(buffer, 0, count);
            await archiveFile.WriteAsync(buffer.AsMemory(0, count), deadline.Token).ConfigureAwait(false);
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(PackageHash, StringComparison.Ordinal))
            throw new InvalidDataException("Google 连接组件校验失败，请重新下载。");
        archiveFile.Position = 0;
        using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read);
        foreach (var name in ToolFiles)
        {
            var entry = archive.GetEntry("platform-tools/" + name) ?? throw new InvalidDataException("连接组件不完整。");
            using var data = entry.Open();
            using var output = File.Create(Path.Combine(stage, name));
            await data.CopyToAsync(output, deadline.Token).ConfigureAwait(false);
        }
    }

    private static string Address(string text, int defaultPort)
    {
        var input = text.Trim();
        if (IPAddress.TryParse(input, out var single) && defaultPort > 0)
            return new IPEndPoint(single, defaultPort).ToString();
        if (!IPEndPoint.TryParse(input, out var endpoint) || endpoint.Port == 0)
            throw new ArgumentException("请输入显示器的 IP 和端口，例如 192.168.1.20:5555。");
        return endpoint.ToString();
    }

    private ProcessStartInfo StartInfo(params string[] args)
    {
        var start = new ProcessStartInfo(Adb) { UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Tools };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var home = Directory.CreateDirectory(Path.Combine(Root, "identity")).FullName;
        start.Environment["ANDROID_USER_HOME"] = Path.Combine(home, ".android");
        start.Environment["ANDROID_SDK_HOME"] = start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
        start.Environment.Remove("ADB_VENDOR_KEYS");
        start.Environment["ADB_MDNS_AUTO_CONNECT"] = "0";
        start.Environment["ADB_MDNS"] = "0";
        return start;
    }

    private async Task EnsureServerAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (server is { HasExited: false }) return;
        Dispose();
        if (!Installed) throw new InvalidOperationException("请先获取 Android 连接组件。");
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        job = new ChildProcessJob();
        try
        {
            // Keep this server in our job. Closing the panel must not stop anyone else's adb server.
            // The Windows ADB server accepts a port-only listener and binds it to loopback by default.
            server = Process.Start(StartInfo("-L", $"tcp:{port}", "--one-device", "lights-out-wireless-only", "server", "nodaemon"))
                ?? throw new IOException("无法启动连接组件。");
            job.Add(server);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            int probeDelayMs = 100;
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (server == null || server.HasExited) break;
                using var probe = new TcpClient();
                try { await probe.ConnectAsync(IPAddress.Loopback, port, deadline.Token); return; }
                catch (SocketException)
                {
                    await Task.Delay(probeDelayMs, deadline.Token);
                    probeDelayMs = Math.Min(800, probeDelayMs * 2);
                }
            }
            throw new IOException("连接组件提前退出，请重新连接。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { Dispose(); throw new TimeoutException("启动本地 ADB 连接超时。"); }
        catch { Dispose(); throw; }
    }

    private async Task<string> RunAsync(string[] arguments, CancellationToken token, string? input = null, int timeoutSeconds = 18)
    {
        token.ThrowIfCancellationRequested();
        if (server is not { HasExited: false } || job == null) throw new IOException("连接已关闭，请重新连接。");
        // -H selects an existing server. Never allow a command to start a replacement daemon.
        var start = StartInfo(["-H", "127.0.0.1", "-P", port.ToString(), .. arguments]);
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        start.RedirectStandardInput = input != null;
        using var process = Process.Start(start) ?? throw new IOException("无法启动 ADB 命令。");
        try
        {
            job.Add(process);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            // Closing the child also releases a pipe read blocked in Windows.
            using var cancellation = deadline.Token.Register(() => StopProcess(process));
            var stdout = ReadOutputAsync(process.StandardOutput, process, 2_100_000, deadline.Token);
            var stderr = ReadOutputAsync(process.StandardError, process, 64 * 1024, deadline.Token);
            await Task.WhenAll(stdout, stderr, WriteInputAsync(), process.WaitForExitAsync(deadline.Token));
            deadline.Token.ThrowIfCancellationRequested();
            var message = (await stdout + "\n" + await stderr).Trim();
            if (process.ExitCode != 0)
            {
                if (message.Length > 2048) message = message[..2048] + "…";
                throw new IOException(message.Length == 0 ? "设备没有响应。" : message);
            }
            return message;

            async Task WriteInputAsync()
            {
                if (input == null) return;
                try { await process.StandardInput.WriteLineAsync(input.AsMemory(), deadline.Token); }
                finally { process.StandardInput.Close(); }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("显示器响应超时，请检查网络或屏上的授权提示。"); }
        finally { StopProcess(process); }
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, Process child, int limit, CancellationToken token)
    {
        var result = new System.Text.StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (count > limit - result.Length)
            {
                StopProcess(child);
                throw new IOException("ADB 返回的数据过大，已结束本次命令。");
            }
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }

    private static void StopProcess(Process child)
    {
        try { if (!child.HasExited) child.Kill(); }
        catch (InvalidOperationException) { /* Already exited. */ }
        catch (System.ComponentModel.Win32Exception) { /* The job also owns assigned children. */ }
    }

    public async Task<string> ConnectAsync(string address, CancellationToken token, bool waitForAuthorization = true)
    {
        var target = Address(address, 5555);
        InvalidateCapabilities();
        Device = null;
        Serial = null;
        await EnsureServerAsync(token);
        var reply = await RunAsync(["connect", target], token, timeoutSeconds: waitForAuthorization ? 18 : 5);
        if (!reply.Contains("connected to " + target, StringComparison.OrdinalIgnoreCase) &&
            !reply.Contains("authenticate to " + target, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"无法连接 {target}。请确认显示器已开启 ADB 调试，端口与屏上显示一致。\n{reply}");
        if (waitForAuthorization)
        {
            try { await RunAsync(["-s", target, "wait-for-device"], token, timeoutSeconds: 45); }
            catch (TimeoutException) { throw new TimeoutException("等待显示器授权超时。请在屏上允许本机调试后重新连接。"); }
        }
        var model = await RunAsync(["-s", target, "shell", "getprop", "ro.product.model"], token,
            timeoutSeconds: waitForAuthorization ? 18 : 5);
        if (string.IsNullOrWhiteSpace(model)) throw new IOException("连接成功，但显示器没有返回型号。");
        Device = target;
        // 序列号读不到不算失败：旧固件可能把它藏起来，此时只当作“不知道是谁”，仍允许连接。
        try
        {
            var serial = (await RunAsync(["-s", target, "shell", "getprop", "ro.serialno"], token, timeoutSeconds: 5)).Trim();
            if (serial.Length is > 0 and < 64 && serial.All(char.IsAsciiLetterOrDigit)) Serial = serial;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { }
        return model;
    }

    /// <summary>Removes one endpoint from this machine's adb server without stopping the server.</summary>
    public async Task DisconnectAsync(string target, CancellationToken token)
    {
        try { await RunAsync(["disconnect", target], token, timeoutSeconds: 5); }
        catch (Exception ex) when (ex is IOException or TimeoutException) { }
        if (string.Equals(Device, target, StringComparison.OrdinalIgnoreCase))
        {
            Device = null;
            Serial = null;
            InvalidateCapabilities();
        }
    }

    public async Task PairAsync(string address, string code, CancellationToken token)
    {
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw new ArgumentException("配对码应为 6 位数字。");
        await EnsureServerAsync(token);
        var reply = await RunAsync(["pair", Address(address, 0)], token, code);
        if (!reply.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)) throw new IOException(reply);
    }

    public Task<string> ShellAsync(string[] args, CancellationToken token) =>
        RunAsync(["-s", Device ?? throw new IOException("请先连接显示器。"), "shell", .. args], token);

    /// <summary>Runs one host-side adb command, such as a port forward.</summary>
    internal Task<string> AdbAsync(string[] arguments, CancellationToken token) =>
        RunAsync(arguments, token);

    /// <summary>Lists the wireless debugging endpoints this machine's adb server has seen over mDNS.</summary>
    internal async Task<string> MdnsServicesAsync(CancellationToken token)
    {
        await EnsureServerAsync(token);
        return await RunAsync(["mdns", "services"], token, timeoutSeconds: 6);
    }

    public async Task CheckConnectionAsync(bool keepAlive, CancellationToken token)
    {
        var device = Device ?? throw new IOException("无线连接已断开。");
        string[] probe = keepAlive ? ["-s", device, "shell", "echo", "lightsout"] : ["-s", device, "get-state"];
        var response = await RunAsync(probe, token, timeoutSeconds: 5);
        if (response != (keepAlive ? "lightsout" : "device")) throw new IOException("显示器未响应。");
    }

    public async Task InstallPackageAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path) || !Path.GetExtension(path).Equals(".apk", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本机的 APK 文件。");
        var result = await RunAsync(["-s", Device ?? throw new IOException("请先连接显示器。"), "install", "-r",
            Path.GetFullPath(path)], token, timeoutSeconds: 120);
        if (!result.Split('\n').Any(line => line.Trim() == "Success")) throw new IOException(result);
    }

    public async Task PushAsync(string local, string remote, CancellationToken token)
    {
        await RunAsync(["-s", Device ?? throw new IOException("请先连接显示器。"), "push", local, remote], token, timeoutSeconds: 60);
        var size = (await ShellAsync(["stat", "-c", "%s", remote], token)).Trim();
        if (size != new FileInfo(local).Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new IOException("组件推送不完整，请重试。");
    }

    public async Task UninstallCompanionAsync(CancellationToken token)
    {
        var result = await RunAsync(["-s", Device ?? throw new IOException("请先连接显示器。"), "uninstall",
            MonitorCompanion.PackageId], token, timeoutSeconds: 120);
        if (!result.Split('\n', StringSplitOptions.TrimEntries).Contains("Success")) throw new IOException(result);
    }

    public void Dispose()
    {
        InvalidateCapabilities();
        PanelToolDeployed = PanelForwarded = PanelResident = false;
        Device = null;
        Serial = null;
        // Also clean up if assignment to the job failed.
        try { if (server != null) StopProcess(server); }
        finally { job?.Dispose(); job = null; server?.Dispose(); server = null; }
    }
}
