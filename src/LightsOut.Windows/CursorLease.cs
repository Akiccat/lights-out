using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public sealed partial class BlackoutSession
{
    private bool cursorOwned;
    private bool unlockShortcutRegistered, menuUnlocked;

    private void SetUnlockShortcut(bool enable)
    {
        if (!directUnlock || unlockShortcutRegistered == enable) return;
        if (enable)
        {
            if (!OverlayNative.RegisterHotKey(receiver, 3, ModControl | ModNoRepeat, VkF9))
                throw new InvalidOperationException($"鼠标解锁快捷键 {UnlockShortcut} 被占用，请释放后再应用。");
        }
        else
        {
            StopMenuUnlock();
            OverlayNative.UnregisterHotKey(receiver, 3);
        }
        unlockShortcutRegistered = enable;
    }

    // 游戏可能一直隐藏系统指针，菜单里也只绘制自己的光标。由用户明确切换，避免误判视角模式。
    private void ToggleMenuUnlock()
    {
        if (!CanUnlockMenu() || !DesktopCatalog.Matches(record.Original.Identity)) { StopMenuUnlock(); return; }
        if (menuUnlocked)
        {
            StopMenuUnlock();
            // 仅用户主动关闭解锁时才立即恢复自己的限制，切出或暂停时不重新锁定。
            ApplyInput();
            return;
        }

        // 有些游戏会在解锁后重新设置 ClipCursor。仅在前台菜单解锁期间复查。
        ReleaseInput();
        menuUnlocked = OverlayNative.SetTimer(receiver, UnlockTimer, 32, 0) != 0;
        if (!menuUnlocked) throw new InvalidOperationException("无法启动菜单鼠标解锁。");
        state = "关灯中 · 鼠标解锁中";
        RefreshMenuUnlock();
    }

    private bool CanUnlockMenu()
    {
        var hwnd = (nint)record.Original.Identity.Handle;
        return unlockShortcutRegistered && activated && displayVerified && !paused && !locked && !suspended
            && !stopping && !disposeRequested && OverlayNative.GetForegroundWindow() == hwnd
            && NativeMethods.GetProp(hwnd, record.WindowTag) == 1
            && NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd)
            && DesktopCatalog.ClientArea(hwnd) == record.Layout.ClientArea;
    }

    private void RefreshMenuUnlock()
    {
        if (!menuUnlocked) return; // KillTimer 后队列里可能还有残留的 WM_TIMER。
        if (!CanUnlockMenu()) { StopMenuUnlock(); return; }
        CursorLease.ReleaseMenuClip(record);
    }

    private void StopMenuUnlock()
    {
        if (!menuUnlocked) return;
        menuUnlocked = false;
        OverlayNative.KillTimer(receiver, UnlockTimer);
        // 不回写先前的裁剪范围。它可能正是导致鼠标卡住的旧坐标。
        state = "关灯中";
    }

    partial void ApplyInput()
    {
        SetUnlockShortcut(true);
        if (!limitCursor || cursorOwned || menuUnlocked) return;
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
    [DllImport("user32.dll", EntryPoint = "ClipCursor", SetLastError = true)] private static extern bool ReleaseCursor(nint rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClipCursor(out NativeMethods.Rect rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    private static PixelRect VirtualDesktop => new(
        GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    internal static bool IsUnrestricted() =>
        GetClipCursor(out var rect) && DesktopCatalog.ToRect(rect) == VirtualDesktop;

    internal static void ReleaseMenuClip(SessionRecord record)
    {
        DesktopCatalog.Check(GetClipCursor(out var rect), "读取菜单鼠标范围");
        var bounds = record.Display.Bounds;
        // 游戏可能把光标钉在一个点上，不能把零宽高的矩形当成未限制。
        if (DesktopCatalog.ToRect(rect) == VirtualDesktop
            || rect.Left >= bounds.Right || (rect.Left < bounds.X && rect.Right <= bounds.X)
            || rect.Top >= bounds.Bottom || (rect.Top < bounds.Y && rect.Bottom <= bounds.Y)) return;

        // ClipCursor 是共享状态，写入前再次确认前台与窗口标记。这里没有申请鼠标约束，不创建恢复文件。
        var hwnd = (nint)record.Original.Identity.Handle;
        if (NativeMethods.GetProp(hwnd, record.WindowTag) == 1 && OverlayNative.GetForegroundWindow() == hwnd)
            DesktopCatalog.Check(ReleaseCursor(0), "解除菜单鼠标限制");
    }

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
