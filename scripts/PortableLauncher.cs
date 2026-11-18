using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class PortableLauncher
{
    [STAThread]
    private static int Main()
    {
        try
        {
            var root = AppDomain.CurrentDomain.BaseDirectory;
            var app = Path.Combine(root, "app");
            var executable = Path.Combine(app, "LightsOut.App.exe");
            if (!File.Exists(executable)) throw new FileNotFoundException("请完整解压压缩包，然后双击 LightsOut.exe。");
            var temporary = Path.Combine(root, "local", "temp");
            Directory.CreateDirectory(temporary);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = app };
            start.EnvironmentVariables["TEMP"] = start.EnvironmentVariables["TMP"] = temporary;
            using (var process = Process.Start(start)) { }
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Lights Out", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
