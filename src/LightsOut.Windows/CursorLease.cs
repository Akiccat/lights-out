using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public sealed partial class BlackoutSession
{
    private bool cursorOwned;

    partial void ApplyInput()
    {
        if (!limitCursor || cursorOwned) return;
        if (!CursorLease.IsUnrestricted()) return; // Respect the game's own clipping policy.
        JsonFiles.Write(cursorFile, record.Layout.ClientArea);
        var rect = DesktopCatalog.FromRect(record.Layout.ClientArea);
        if (!CursorLease.ClipCursor(ref rect))
        {
            File.Delete(cursorFile);
            throw new InvalidOperationException("无法限制鼠标区域。");
        }
        cursorOwned = true;
    }

    partial void ReleaseInput()
    {
        if (!cursorOwned) return;
        CursorLease.ReleaseIfOwned(cursorFile, record.Layout.ClientArea);
        cursorOwned = false;
    }
}

public static class CursorLease
{
    [DllImport("user32.dll")] internal static extern bool ClipCursor(ref NativeMethods.Rect rect);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] private static extern bool ReleaseCursor(nint rect);
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out NativeMethods.Rect rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    internal static bool IsUnrestricted() =>
        GetClipCursor(out var rect) && DesktopCatalog.ToRect(rect) == new PixelRect(
            GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    public static void ReleaseIfOwned(string path, PixelRect expected)
    {
        if (!File.Exists(path)) return;
        if (JsonFiles.Read<PixelRect>(path) != expected) throw new InvalidDataException("鼠标恢复记录不匹配。");
        DesktopCatalog.Check(GetClipCursor(out var current), "读取鼠标约束");
        if (DesktopCatalog.ToRect(current) == expected)
            DesktopCatalog.Check(ReleaseCursor(0), "释放鼠标约束");
        File.Delete(path);
    }
}
