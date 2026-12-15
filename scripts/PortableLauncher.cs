using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class PortableLauncher
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            // 更新模式由运行中的设置界面发起：用本启动器的副本替换 app 目录，再重新拉起新版本。
            if (args.Length > 0 && args[0] == "--apply-update")
            {
                if (args.Length < 3) throw new ArgumentException("缺少更新参数。");
                return ApplyUpdate(args[1], args[2]);
            }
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

    private static int ApplyUpdate(string root, string appProcessId)
    {
        var updateDir = Path.Combine(root, "local", "update");
        var stage = Path.Combine(updateDir, "stage");
        var result = Path.Combine(updateDir, "result.txt");
        try
        {
            if (!File.Exists(Path.Combine(stage, "LightsOut.portable")) || !Directory.Exists(Path.Combine(stage, "app")))
                throw new InvalidOperationException("更新暂存目录不完整，请回到设置界面重新下载。");

            int pid;
            if (int.TryParse(appProcessId, out pid))
            {
                try { using (var parent = Process.GetProcessById(pid)) parent.WaitForExit(30000); }
                catch (ArgumentException) { }
            }
            StopOwnProcesses(root, "LightsOut.App", 10000);
            StopOwnProcesses(root, "LightsOut.Host", 10000);
            Thread.Sleep(400);

            var appDir = Path.Combine(root, "app");
            var newApp = Path.Combine(stage, "app");
            Retry(delegate { ReplaceDirectory(newApp, appDir); });
            Retry(delegate { File.Copy(Path.Combine(stage, "LightsOut.exe"), Path.Combine(root, "LightsOut.exe"), true); });
            Retry(delegate { File.Copy(Path.Combine(stage, "LightsOut.portable"), Path.Combine(root, "LightsOut.portable"), true); });

            File.WriteAllText(result, "ok");
            try { Directory.Delete(stage, true); } catch { }
            try { File.Delete(Path.Combine(updateDir, "download.zip")); } catch { }
            Process.Start(new ProcessStartInfo(Path.Combine(root, "LightsOut.exe")) { UseShellExecute = true, WorkingDirectory = root });
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(result, "error: " + ex.Message); } catch { }
            return 2;
        }
    }

    // 结束仍占用 app 目录的旧进程（设置界面、常驻 Host 及其 worker）。
    private static void StopOwnProcesses(string root, string processName, int timeoutMs)
    {
        var prefix = Path.Combine(root, "app") + Path.DirectorySeparatorChar;
        var deadline = Environment.TickCount + timeoutMs;
        while (true)
        {
            var alive = new List<Process>();
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    var path = process.MainModule.FileName;
                    if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!process.HasExited) alive.Add(process);
                        else process.Dispose();
                    }
                    else process.Dispose();
                }
                catch { process.Dispose(); }
            }
            if (alive.Count == 0) return;
            foreach (var process in alive)
            {
                try { if (!process.HasExited) process.Kill(); } catch { }
                process.Dispose();
            }
            if (Environment.TickCount > deadline) return;
            Thread.Sleep(200);
        }
    }

    private static void ReplaceDirectory(string source, string target)
    {
        var backup = target + ".old";
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
        if (Directory.Exists(target)) Directory.Move(target, backup);
        try { Directory.Move(source, target); }
        catch
        {
            if (!Directory.Exists(target) && Directory.Exists(backup)) Directory.Move(backup, target);
            throw;
        }
        try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { }
    }

    private static void Retry(Action action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { action(); return; }
            catch (IOException) { if (attempt >= 20) throw; }
            catch (UnauthorizedAccessException) { if (attempt >= 20) throw; }
            Thread.Sleep(250);
        }
    }
}
