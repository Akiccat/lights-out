using System.Diagnostics;
using System.Security.Principal;
using LightsOut.Core;

namespace LightsOut.Host;

internal static class SessionStore
{
    internal static string Root => SessionConnection.DataDirectory;
    internal static string Sessions => Path.Combine(Root, "sessions");
    internal static string ActivePath => Path.Combine(Root, "active.json");
    internal static string UserKey
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? throw new InvalidOperationException("无法获取当前用户标识。");
        }
    }
    internal static string RecordPath(Guid id) => Path.Combine(Sessions, id.ToString("N") + ".json");
    internal static string ResultPath(Guid id, string action) => Path.Combine(Sessions, id.ToString("N") + "." + action + ".json");
    internal static string MarkerPath(Guid id) => Path.Combine(Sessions, id.ToString("N") + ".armed");
    internal static string ControlPipe(Guid id) => $"LightsOut.{UserKey}.{id:N}";

    internal static FileStream Lock(string name)
    {
        Directory.CreateDirectory(Root);
        try { return new FileStream(Path.Combine(Root, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new InvalidOperationException("另一个管理会话或恢复进程仍在运行，请先执行 restore 或稍后重试。", ex); }
    }

    internal static SessionRecord Read(Guid id)
    {
        var session = JsonFiles.Read<SessionRecord>(RecordPath(id));
        if (session.SchemaVersion != 1 || session.Id != id || session.Original is null
            || session.Original.Identity is null || session.Original.Placement is null
            || session.Display is null || session.Layout is null || session.HostProcessId <= 0 || session.HostStartUtcTicks <= 0
            || session.Original.Identity.Handle <= 0 || session.Original.Identity.ProcessId <= 0
            || session.Original.Identity.ProcessStartUtcTicks <= 0 || session.Original.WindowArea.IsEmpty
            || session.Original.Placement.NormalPosition.IsEmpty || session.Display.Bounds.IsEmpty
            || session.Layout.ClientArea.IsEmpty)
            throw new InvalidDataException("恢复记录版本或窗口身份无效。");
        return session;
    }

    internal static IReadOnlyList<Guid> Pending()
    {
        if (!Directory.Exists(Sessions)) return [];
        return Directory.EnumerateFiles(Sessions, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => Guid.TryParseExact(name, "N", out _))
            .Select(name => Guid.ParseExact(name!, "N")).ToArray();
    }

    internal static bool ProcessMatches(int pid, long ticks)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == ticks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static void Complete(SessionRecord session, OperationResult result)
    {
        JsonFiles.Write(ResultPath(session.Id, "recovery"), result);
        if (result.Success)
        {
            File.Delete(RecordPath(session.Id));
            File.Delete(MarkerPath(session.Id));
            File.Delete(ResultPath(session.Id, "apply"));
            File.Delete(ResultPath(session.Id, "restore"));
        }
        if (File.Exists(ActivePath))
        {
            try
            {
                var active = JsonFiles.Read<ActiveSession>(ActivePath);
                if (active.Id == session.Id) File.Delete(ActivePath);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
            {
                // Complete runs under the recovery lease. An unreadable index cannot identify a live session.
                File.Delete(ActivePath);
            }
        }
    }
}
