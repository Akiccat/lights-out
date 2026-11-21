using System.Diagnostics;
using System.Runtime.InteropServices;
using LightsOut.Core;

namespace LightsOut.Windows;

public sealed partial class BlackoutSession
{
    private const uint TrayEvent = 0x8030;
    private uint explorerRestart;
    private TrayNative.IconData icon;
    private bool trayAdded;

    partial void InstallTray()
    {
        explorerRestart = TrayNative.RegisterWindowMessageW("TaskbarCreated");
        TrayNative.ExtractIconExW(Environment.ProcessPath!, 0, 0, out var smallIcon, 1);
        icon = new TrayNative.IconData { Size = (uint)Marshal.SizeOf<TrayNative.IconData>(),
            Window = receiver, Id = 1, Flags = 1 | 2 | 4 | 0x80, Callback = TrayEvent,
            Icon = smallIcon, Tip = shrink ? "Lights Out · 精简模式（右键退出）" : "Lights Out · 关灯",
            Info = "", InfoTitle = "", Version = 4 };
        AddIcon();
    }

    private void AddIcon()
    {
        if (!TrayNative.Shell_NotifyIconW(0, ref icon)) throw new InvalidOperationException("无法创建托盘退出入口。");
        trayAdded = true;
        DesktopCatalog.Check(TrayNative.Shell_NotifyIconW(4, ref icon), "设置托盘菜单");
    }

    partial void RemoveTray()
    {
        if (trayAdded) TrayNative.Shell_NotifyIconW(2, ref icon);
        if (icon.Icon != 0) TrayNative.DestroyIcon(icon.Icon);
    }

    partial void ProcessTrayMessage(uint msg, nuint wp, nint lp, ref bool handled)
    {
        if (explorerRestart != 0 && msg == explorerRestart)
        {
            BindTaskbarEvents();
            AddIcon();
            Reconcile();
            handled = true;
            return;
        }
        if (msg != TrayEvent) return;
        handled = true;
        var evt = (int)(lp.ToInt64() & 0xffff);
        if (evt == 0x7b || evt == 0x401 || (evt == 0x400 && shrink))
            ShowTrayMenu();
        else if (evt == 0x400 && !shrink)
            OpenSettings();
    }

    private void ShowTrayMenu()
    {
        var menu = TrayNative.CreatePopupMenu();
        if (menu == 0) throw new InvalidOperationException("无法打开关灯菜单。");
        try
        {
            if (!shrink)
            {
                TrayNative.AppendMenuW(menu, 0, 1, "打开设置");
                TrayNative.AppendMenuW(menu, activated ? 0u : 1u, 2, paused ? "继续关灯" : "暂停关灯");
                TrayNative.AppendMenuW(menu, 0x800, 0, "");
            }
            TrayNative.AppendMenuW(menu, 0, 3, $"恢复并退出\t{RestoreShortcut}");
            TrayNative.GetCursorPos(out var point);
            TrayNative.SetForegroundWindow(receiver);
            Reconcile(); // The global foreground hook skips this process's own tray window.
            var action = TrayNative.TrackPopupMenu(menu, 0x102, point.X, point.Y, 0, receiver, 0);
            OverlayNative.PostMessageW(receiver, 0, 0, 0);
            if (action == 1 && !shrink) OpenSettings();
            if (action == 2 && !shrink) Post(ChangePause);
            if (action == 3) End("已从托盘退出");
        }
        finally { TrayNative.DestroyMenu(menu); }
    }

    private static void OpenSettings()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "LightsOut.App.exe");
        if (!File.Exists(executable))
            executable = Path.Combine(ProductPaths.Root, "src", "LightsOut.App", "bin", "x64", "Release",
                "net10.0-windows10.0.26100.0", "win-x64", "LightsOut.App.exe");
        if (File.Exists(executable))
        {
            try
            {
                Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable)! })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC was dismissed. */ }
        }
    }
}

internal static class TrayNative
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern bool Shell_NotifyIconW(uint action, ref IconData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern uint ExtractIconExW(string path, int index, nint large, out nint small, uint count);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll")] internal static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern bool AppendMenuW(nint menu, uint flags, nuint id, string title);
    [DllImport("user32.dll")] internal static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint w);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out NativeMethods.Point point);
    [DllImport("user32.dll")] internal static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
}
