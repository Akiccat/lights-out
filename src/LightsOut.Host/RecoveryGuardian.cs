using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using LightsOut.Core;

namespace LightsOut.Host;

internal static class RecoveryGuardian
{
    internal static async Task<int> RunAsync(Guid id, string pipeName)
    {
        using var guardianLease = SessionStore.Lock("guardian.lock");
        var session = SessionStore.Read(id);
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        StreamWriter? writer = null;
        try
        {
            if (!SessionStore.ProcessMatches(session.HostProcessId, session.HostStartUtcTicks))
                return await RecoverAsync(session, null);
            using var parent = Process.GetProcessById(session.HostProcessId);
            // Hold this exact process handle across PID reuse.
            _ = parent.Handle;
            if (parent.StartTime.ToUniversalTime().Ticks != session.HostStartUtcTicks)
                return await RecoverAsync(session, null);
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await pipe.ConnectAsync(startup.Token);
            writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await writer.WriteLineAsync("READY " + id.ToString("N"));
            // No polling. A pipe disconnect is also a reason to restore.
            using var watches = new CancellationTokenSource();
            var command = reader.ReadLineAsync(watches.Token).AsTask();
            var exit = parent.WaitForExitAsync(watches.Token);
            try
            {
                var finished = await Task.WhenAny(exit, command);
                await finished;
            }
            finally { watches.Cancel(); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            // Startup failure occurs before the parent is allowed to change any window.
        }
        return await RecoverAsync(session, writer);
    }

    private static async Task<int> RecoverAsync(SessionRecord session, StreamWriter? writer)
    {
        OperationResult result;
        try { result = await WorkerRunner.RunAsync(session, "restore"); }
        catch (Exception ex) { result = new OperationResult(false, "恢复进程失败：" + ex.Message); }
        SessionStore.Complete(session, result);
        if (writer is not null)
        {
            try { await writer.WriteLineAsync(JsonSerializer.Serialize(result)); }
            catch (IOException) { /* Parent crashed; the durable recovery result remains. */ }
        }
        return result.Success ? 0 : 1;
    }
}
