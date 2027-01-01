using System.Text;
using System.Text.Json;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.Host;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            ProductPaths.InitializeProcessDirectories();
            if (args.Length == 0 || !args[0].StartsWith("__", StringComparison.Ordinal))
                Console.OutputEncoding = Encoding.UTF8;
            DesktopCatalog.EnsurePhysicalCoordinates();
            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("错误：" + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args, Action<OperationResult>? notify = null)
    {
        if (args.Length > 2 && args[0] == "__ui" && Guid.TryParseExact(args[1], "N", out var nonce))
        {
            using var channel = new System.IO.Pipes.NamedPipeClientStream(".", $"LightsOut.Start.{nonce:N}",
                System.IO.Pipes.PipeDirection.Out, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            await channel.ConnectAsync(5000);
            using var output = new StreamWriter(channel) { AutoFlush = true };
            var sent = false;
            void Reply(OperationResult response)
            {
                if (sent) return;
                output.WriteLine(JsonSerializer.Serialize(response));
                sent = true;
                output.Dispose();
            }
            try
            {
                return await RunAsync(args[2..], Reply);
            }
            catch (Exception ex) { Reply(new(false, ex.Message)); return 1; }
        }
        if (args.Length == 4 && args[0] == "__work")
            return await WorkerRunner.ExecuteAsync(Guid.ParseExact(args[1], "N"), args[2], args[3]);
        if (args.Length == 3 && args[0] == "__guard")
            return await RecoveryGuardian.RunAsync(Guid.ParseExact(args[1], "N"), args[2]);

        var command = new CommandLine(args);
        switch (command.Command)
        {
            case "help": case "--help": case "-h":
                Console.WriteLine(Help);
                return 0;
            case "displays":
                var displays = DesktopCatalog.Displays();
                if (command.Has("json")) WriteJson(displays);
                else foreach (var display in displays)
                    Console.WriteLine($"{display.DeviceName}  {(display.IsPrimary ? "[主屏]" : "")}  {display.FriendlyName}\n  像素范围：{display.Bounds}\n  设备标识：{display.DeviceId}");
                return 0;
            case "windows":
                var windows = DesktopCatalog.Windows();
                if (command.Has("json")) WriteJson(windows);
                else foreach (var window in windows)
                    Console.WriteLine($"0x{window.Identity.Handle:X}  PID {window.Identity.ProcessId}  {window.Identity.ProcessName}  {window.Title}\n  客户区：{window.ClientArea}  DPI：{window.Dpi}  启动标记：{window.Identity.ProcessStartUtcTicks}");
                return 0;
            case "plan":
                var planDisplay = command.Display();
                WriteJson(new { Display = planDisplay, Plan = LayoutCalculator.Calculate(planDisplay.Bounds, command.Layout()) });
                return 0;
            case "apply":
                if (!command.Has("windowed"))
                    throw new ArgumentException("请先在游戏中选择普通窗口或无边框窗口，再加 --windowed。");
                var target = command.Display();
                var plan = LayoutCalculator.Calculate(target.Bounds, command.Layout());
                string[] modes = ["position-only", "direct-unlock", "thumbnail-only"];
                if (modes.Count(command.Has) > 1)
                    throw new ArgumentException("--position-only、--direct-unlock、--thumbnail-only 只能选择一项。");
                if (command.Has("clip") && (command.Has("position-only") || command.Has("thumbnail-only")))
                    throw new ArgumentException("--clip 不能和 --position-only 或 --thumbnail-only 同时使用。");
                var scaling = command.Has("position-only") ? WindowScaling.PositionOnly
                    : command.Has("thumbnail-only") ? WindowScaling.ThumbnailOnly
                    : command.Has("direct-unlock") ? WindowScaling.DirectUnlock : WindowScaling.Auto;
                var (code, restoreGamePid) = await SessionCoordinator.ApplyAsync(
                    () => WindowController.Capture(command.Handle(), command.Integer("pid"), command.Has("started") ? command.Long("started") : null),
                    target, plan, command.Has("blackout") || command.Has("shrink") || command.Has("clip") ||
                        scaling is WindowScaling.DirectUnlock or WindowScaling.ThumbnailOnly,
                    command.Has("shrink"), command.Has("clip"), scaling, notify);
                if (notify != null && command.Has("shrink")) await ReopenSettingsAsync(restoreGamePid);
                return code;
            case "restore":
                return await SessionCoordinator.RequestRestoreAsync();
            case "recover":
                return await SessionCoordinator.RecoverAsync(Guid.Parse(command.Require("session")));
            case "status":
                var active = File.Exists(SessionStore.ActivePath) ? JsonFiles.Read<ActiveSession>(SessionStore.ActivePath) : null;
                WriteJson(new
                {
                    Active = active,
                    HostAlive = active is not null && SessionStore.ProcessMatches(active.HostProcessId, active.HostStartUtcTicks),
                    RecoveryRecords = SessionStore.Pending(),
                    DataDirectory = SessionStore.Root
                });
                return 0;
            default:
                throw new ArgumentException("未知命令。");
        }
    }

    private static void WriteJson<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, JsonFiles.Options));

    /// <summary>
    /// 精简会话由设置界面发起，应用成功后设置界面会退场。会话结束后把界面叫回来，
    /// 否则按完 Ctrl+F10 就只剩一个空桌面，必须手动重新启动程序。
    /// </summary>
    private static async Task ReopenSettingsAsync(int restoreGamePid)
    {
        // 设置界面发现仍是精简会话会直接退出，所以等恢复组件把活动会话记录清掉再启动。
        for (var attempt = 0; attempt < 25 && File.Exists(SessionStore.ActivePath); attempt++)
            await Task.Delay(200);
        SettingsLauncher.Open(restoreGamePid);
    }

    private const string Help = $"""
        Lights Out · 关灯与窗口恢复

        displays [--json]          列出显示器物理像素范围与设备标识
        windows [--json]           列出可选择的窗口、HWND、PID 和启动标记
        plan --preset NAME ...    只计算布局，不修改窗口
        apply --hwnd HANDLE --pid PID --windowed --preset NAME ...
                                  应用布局并保持会话；Ctrl+C 恢复并退出
        restore                   通知当前会话恢复原窗口并退出
        status                    查看当前会话、待处理恢复记录与数据目录
        recover --session GUID    原 Host 退出后，重试指定会话的恢复

        布局参数：
          --preset diagonal|fit|exactfit|custom
          --ratio W:H             宽高比，例如 16:9、21:9、32:9
          --display DEVICE        displays 输出的设备名称；默认主屏
          --width N --height N    custom 必填，物理客户区像素
          --align top-left|top|top-right|left|center|right|bottom-left|bottom|bottom-right
          --position-x X --position-y Y   自由定位，两个值均为 0 到 1，左上角为原点
          --panel-inches N        面板对角线校准，默认 31.5
          --target-inches N       diagonal 的目标对角线，默认 24
          --started TICKS         apply 可选：核对 windows 输出的进程启动标记
          --blackout              仅在游戏前台显示黑边，铺满屏幕的窗口使用 DWM 等比缩小画面
          --shrink                精简关灯会话，托盘仅保留恢复并退出
          --clip                  游戏处于前台时将鼠标限制在客户区，DWM 缩放时不可用
          --position-only         仅移动窗口，实际客户区尺寸与目标不符时停止。可配合 --blackout 使用
          --thumbnail-only        仅缩放同屏原画面，窗口条件变化时停止
          --direct-unlock         直接调整窗口，游戏菜单中按 {BlackoutSession.UnlockShortcut} 切换鼠标解锁，切出游戏自动停止

        请选择普通窗口或无边框窗口，并明确选择 HWND 和 PID。
        默认 apply 仅调整布局。关灯时可用 {BlackoutSession.RestoreShortcut} 恢复原窗口并结束会话。
        HDR、VRR、游戏实际渲染尺寸及兼容性由你亲自确认。
        """;
}
