using System.ComponentModel;
using System.Diagnostics;
using LightsOut.Core;

namespace LightsOut.Windows;

/// <summary>
/// 重新打开设置界面。精简模式下应用成功后设置界面会退场，会话结束后由 Host 把它叫回来，
/// 否则按完 Ctrl+F10 就什么都不剩了。
/// </summary>
public static class SettingsLauncher
{
    public static void Open()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "LightsOut.App.exe");
        if (!File.Exists(executable))
        {
            var platform = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent?.Parent?.Name == "x64" ? "x64" : "";
            executable = Path.Combine(ProductPaths.Root, "src", "LightsOut.App", "bin", platform, "Release",
                "net10.0-windows10.0.26100.0", "win-x64", "LightsOut.App.exe");
        }
        if (!File.Exists(executable)) return;
        try
        {
            Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable)! })?.Dispose();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC was dismissed. */ }
    }
}
