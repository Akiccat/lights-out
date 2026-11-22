using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.Host;

internal static class WorkerRunner
{
    internal static Process Start(params string[] arguments)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法定位 Host 程序。");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("无法启动恢复/窗口操作进程。");
    }

    internal static NamedPipeServerStream Server(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    internal static async Task<OperationResult> RunAsync(SessionRecord session, string action)
    {
        var resultPath = SessionStore.ResultPath(session.Id, action);
        File.Delete(resultPath);
        var gateName = $"LightsOut.Work.{Guid.NewGuid():N}";
        using var pipe = Server(gateName);
        using var job = new ChildProcessJob();
        using var process = Start("__work", session.Id.ToString("N"), action, gateName);
        try
        {
            // The worker cannot touch the window until assignment and the GO message.
            job.Add(process);
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await pipe.WaitForConnectionAsync(startup.Token);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync("GO".AsMemory(), startup.Token);
            using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await process.WaitForExitAsync(completion.Token);
            if (!File.Exists(resultPath))
                return new OperationResult(false, $"窗口操作进程未返回结果（退出码 {process.ExitCode}）。");
            return JsonFiles.Read<OperationResult>(resultPath);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(cleanup.Token);
            return new OperationResult(false, "窗口操作超时或无法建立保护：" + ex.Message);
        }
    }

    internal static async Task<int> ExecuteAsync(Guid id, string action, string gateName)
    {
        if (action is not ("apply" or "restore")) throw new ArgumentException("内部操作无效。");
        using var pipe = new NamedPipeClientStream(".", gateName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        if (await reader.ReadLineAsync(timeout.Token) != "GO") return 2;
        var session = SessionStore.Read(id);
        OperationResult result;
        try
        {
            result = action == "apply"
                ? await WindowController.ApplyAsync(session, () => JsonFiles.Write(SessionStore.MarkerPath(id), new { Armed = true }))
                : await RecoverWindowAndInputAsync(session);
        }
        catch (Exception ex)
        {
            result = new OperationResult(false, ex.Message);
        }
        JsonFiles.Write(SessionStore.ResultPath(id, action), result);
        return result.Success ? 0 : 1;
    }

    private static async Task<OperationResult> RecoverWindowAndInputAsync(SessionRecord session)
    {
        var errors = new List<string>();
        try { await TaskbarVisibility.RecoverAsync(session); }
        catch (Exception ex) { errors.Add(ex.Message); }
        try { CursorLease.ReleaseIfOwned(SessionStore.ResultPath(session.Id, "cursor"), session.Layout.ClientArea); }
        catch (Exception ex) { errors.Add(ex.Message); }
        var marker = SessionStore.MarkerPath(session.Id);
        var result = await WindowController.RestoreAsync(session, File.Exists(marker), () => File.Delete(marker));
        return errors.Count == 0 ? result : result with { Success = false, Message = result.Message + " · " + string.Join(" · ", errors) };
    }
}
