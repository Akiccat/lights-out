using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using LightsOut.Core;

namespace LightsOut.App;

internal static class HostClient
{
    private static string HostExecutable
    {
        get
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "LightsOut.Host.exe");
            if (File.Exists(bundled)) return bundled;
            // 从源码编译时，App 和 Host 要取同一套输出，防止另一目录的旧 Host 不认识新的缩放参数。
            var platform = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent?.Parent?.Name == "x64" ? "x64" : "";
            var built = Path.Combine(ProductPaths.Root, "src", "LightsOut.Host", "bin", platform,
                "Release", "net10.0-windows", "win-x64", "LightsOut.Host.exe");
            return File.Exists(built) ? built : throw new FileNotFoundException("找不到 LightsOut.Host.exe，请完整解压便携包。");
        }
    }

    internal static void CheckAvailable() => _ = HostExecutable;

    private static ProcessStartInfo StartInfo(IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(HostExecutable) { UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    public static async Task<OperationResult> ApplyAsync(WindowInfo game, DisplayInfo display, LayoutRequest layout,
        bool shrink, bool clip, WindowScaling scaling)
    {
        var token = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream("LightsOut.Start." + token, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var id = game.Identity;
        string[] alignments = ["top-left","top","top-right","left","center","right","bottom-left","bottom","bottom-right"];
        var args = new List<string> { "__ui", token, "apply", "--windowed", "--blackout", "--hwnd", $"0x{id.Handle:X}",
            "--pid", id.ProcessId.ToString(CultureInfo.InvariantCulture), "--started", id.ProcessStartUtcTicks.ToString(CultureInfo.InvariantCulture),
            "--display", display.DeviceName, "--preset", layout.Preset.ToString().ToLowerInvariant(),
            "--panel-inches", layout.PanelDiagonalInches.ToString("R", CultureInfo.InvariantCulture) };
        if (layout.Position is { } position)
            args.AddRange(["--position-x", position.X.ToString("R", CultureInfo.InvariantCulture),
                "--position-y", position.Y.ToString("R", CultureInfo.InvariantCulture)]);
        else
            args.AddRange(["--align", alignments[(int)layout.Alignment]]);
        if (layout.Preset == Preset.Custom)
            args.AddRange(["--width", layout.Width!.Value.ToString(CultureInfo.InvariantCulture), "--height", layout.Height!.Value.ToString(CultureInfo.InvariantCulture)]);
        if (layout.Preset is Preset.Diagonal or Preset.Overwatch)
            args.AddRange(["--target-inches", layout.TargetDiagonalInches.ToString("R", CultureInfo.InvariantCulture)]);
        if (layout.Ratio is { } ratio) args.AddRange(["--ratio", ratio.ToString()]);
        if (clip) args.Add("--clip");
        if (scaling == WindowScaling.DirectUnlock) args.Add("--direct-unlock");
        if (scaling == WindowScaling.PositionOnly) args.Add("--position-only");
        if (scaling == WindowScaling.ThumbnailOnly) args.Add("--thumbnail-only");
        if (shrink) args.Add("--shrink");
        using var process = Process.Start(StartInfo(args)) ?? throw new IOException("无法启动窗口管理程序。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        try
        {
            var connect = server.WaitForConnectionAsync(timeout.Token);
            var exit = process.WaitForExitAsync(timeout.Token);
            await Task.WhenAny(connect, exit);
            if (!connect.IsCompletedSuccessfully && process.HasExited)
                throw new IOException($"Host 启动失败（{process.ExitCode}），请检查解压目录是否可写。");
            await connect;
            using var reader = new StreamReader(server);
            var message = await reader.ReadLineAsync(timeout.Token);
            return JsonSerializer.Deserialize<OperationResult>(message ?? throw new IOException("窗口管理程序已退出。"))
                ?? throw new IOException("无法读取布局结果。");
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(); // Its independent guardian owns rollback.
            throw new TimeoutException("等待窗口管理程序超时，已中止会话并交由恢复组件处理。");
        }
        finally { timeout.Cancel(); } // Release the losing process/pipe wait even when the Host stays running.
    }

    public static Guid? PendingRecovery()
    {
        var records = Path.Combine(SessionConnection.DataDirectory, "sessions");
        if (!Directory.Exists(records)) return null;
        foreach (var path in Directory.EnumerateFiles(records, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) return id;
        return null;
    }

    public static async Task<string> RecoverAsync(Guid id)
    {
        var start = StartInfo(["recover", "--session", id.ToString("N")]);
        start.RedirectStandardError = start.RedirectStandardOutput = true;
        start.StandardOutputEncoding = start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new IOException("无法启动恢复组件。");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(deadline.Token)).WaitAsync(deadline.Token);
            return (await output + await error).Trim();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            throw new TimeoutException("恢复操作超时，请查看会话恢复记录。");
        }
    }
}
