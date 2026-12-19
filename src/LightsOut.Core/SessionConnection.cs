using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace LightsOut.Core;

public sealed record SessionView(string State, bool Ready, bool Paused, bool Shrink, PixelRect Requested, PixelRect? Actual,
    string? RestoreShortcut = null);
public sealed record ControlReply(bool Success, string Message, SessionView? View = null);
public sealed record PreviousProjection(WindowIdentity Window, PixelRect Source, PixelRect Target,
    string DisplayId, bool Maximized, bool Topmost);
public sealed record SessionReport(Guid Id, string Reason, OperationResult Recovery, PreviousProjection? Projection = null);

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class SessionConnection
{
    public static string DataDirectory
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return Path.Combine(ProductPaths.Root, "local", "sessions", identity.User!.Value);
        }
    }
    public static string ActivePath => Path.Combine(DataDirectory, "active.json");
    public static string ReportPath => Path.Combine(DataDirectory, "last-session.json");

    public static ActiveSession? Current()
    {
        try
        {
            var session = JsonFiles.Read<ActiveSession>(ActivePath);
            using var host = Process.GetProcessById(session.HostProcessId);
            return !host.HasExited && host.StartTime.ToUniversalTime().Ticks == session.HostStartUtcTicks ? session : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or ArgumentException
            or InvalidOperationException or JsonException or InvalidDataException or System.ComponentModel.Win32Exception) { return null; }
    }

    public static async Task<ControlReply> SendAsync(ActiveSession active, string command)
    {
        using var client = new NamedPipeClientStream(".", active.ControlPipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await client.ConnectAsync(2500, deadline.Token);
        using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, leaveOpen: true);
        await writer.WriteLineAsync(command);
        var message = await reader.ReadLineAsync(deadline.Token);
        return JsonSerializer.Deserialize<ControlReply>(message ?? throw new IOException("会话已结束。"))
            ?? throw new IOException("Host 的响应为空。");
    }
}
