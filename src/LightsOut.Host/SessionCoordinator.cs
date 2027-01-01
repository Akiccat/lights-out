using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using LightsOut.Core;
using LightsOut.Windows;

namespace LightsOut.Host;

internal static class SessionCoordinator
{
    internal static async Task<(int ExitCode, int RestoreGamePid)> ApplyAsync(Func<WindowSnapshot> capture, DisplayInfo display, LayoutPlan layout,
        bool blackout, bool shrink, bool clip, WindowScaling scaling, Action<OperationResult>? notify)
    {
        using var lease = SessionStore.Lock("host.lock");
        using (SessionStore.Lock("guardian.lock")) { }
        // 崩溃留下的记录会挡住新会话，先清掉已经不可能还原的那批。
        SessionStore.Prune(TimeSpan.FromDays(7));
        var pending = SessionStore.Pending();
        if (pending.Count != 0)
            throw new InvalidOperationException($"存在待处理恢复记录，请先运行 recover --session {pending[0]:N}。");
        // Capture only after taking the session lease: another session may have just restored.
        var original = capture();
        var (useThumbnail, scalingError) = WindowController.PlanScaling(original.ClientArea, display.Bounds,
            layout.ClientArea, DesktopCatalog.Displays(), scaling);
        if (scalingError != null) throw new InvalidOperationException(scalingError);
        if (useThumbnail && !blackout)
            throw new InvalidOperationException("铺满屏幕的游戏需使用 --blackout 缩放画面，不能直接调整窗口。");
        if (useThumbnail && clip)
            throw new InvalidOperationException("原画面缩放需要完整的鼠标输入范围，请关闭鼠标限制或移除 --clip。");
        // 已匹配尺寸的普通窗口只平移，避免外框补偿过程中短暂改变客户区。
        var positionOnly = useThumbnail || scaling == WindowScaling.PositionOnly ||
            (original.Placement.ShowCommand != 3 &&
             original.ClientArea.Width == layout.ClientArea.Width && original.ClientArea.Height == layout.ClientArea.Height);
        using var host = Process.GetCurrentProcess();
        var session = new SessionRecord(1, Guid.NewGuid(), host.Id, host.StartTime.ToUniversalTime().Ticks,
            DateTimeOffset.UtcNow, original, display, layout, useThumbnail, positionOnly);
        JsonFiles.Write(SessionStore.RecordPath(session.Id), session);
        var active = new ActiveSession(session.Id, host.Id, session.HostStartUtcTicks, SessionStore.ControlPipe(session.Id), layout.ClientArea, shrink);
        JsonFiles.Write(SessionStore.ActivePath, active);

        var guardianPipeName = $"LightsOut.Guard.{Guid.NewGuid():N}";
        using var guardianPipe = WorkerRunner.Server(guardianPipeName);
        using var guardian = WorkerRunner.Start("__guard", session.Id.ToString("N"), guardianPipeName);
        using var lifetime = new CancellationTokenSource();
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        BlackoutSession? overlay = null;
        string? ending = null;
        OperationResult? application = null;
        ControlReply Control(string command)
        {
            var current = overlay;
            var result = Volatile.Read(ref application);
            if (command == "Toggle")
            {
                if (shrink || current is null || result?.Success != true)
                    return new(false, "当前会话只允许恢复退出。");
                current.Toggle();
            }
            else if (command != "GetStatus") return new(false, "未知会话操作。");
            return new(true, "", new(current?.State ?? (result == null ? "正在应用" : "窗口布局已应用"),
                result?.Success == true, current?.Paused == true, shrink, layout.ClientArea, result?.ActualClientArea,
                current != null && result?.Success == true ? BlackoutSession.RestoreShortcut : null));
        }
        int restoreClient = 0;
        var controlTask = ServeControlAsync(active, () =>
        {
            Volatile.Write(ref restoreClient, 1);
            stop.TrySetResult();
        }, recovered.Task, Control, lifetime.Token);
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        if (notify is null) Console.CancelKeyPress += cancel;
        OperationResult? recovery = null;
        var applied = false;
        StreamWriter? guardianWriter = null;
        StreamReader? guardianReader = null;
        try
        {
            using var readyDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await guardianPipe.WaitForConnectionAsync(readyDeadline.Token);
            guardianWriter = new StreamWriter(guardianPipe, leaveOpen: true) { AutoFlush = true };
            guardianReader = new StreamReader(guardianPipe, leaveOpen: true);
            if (await guardianReader.ReadLineAsync(readyDeadline.Token) != "READY " + session.Id.ToString("N"))
                throw new InvalidOperationException("恢复组件未确认原窗口记录，未进行窗口修改。");
            if (blackout)
            {
                overlay = new BlackoutSession(session, shrink, clip, SessionStore.ResultPath(session.Id, "cursor"),
                    reason => { ending = reason; stop.TrySetResult(); }, scaling == WindowScaling.DirectUnlock);
                await overlay.Ready.WaitAsync(TimeSpan.FromSeconds(8));
            }
            if (stop.Task.IsCompleted) throw new InvalidOperationException("会话启动已取消。");
            var result = await WorkerRunner.RunAsync(session, "apply");
            Console.WriteLine(result.Message);
            if (result.ActualClientArea is { } actual) Console.WriteLine($"实际客户区：{actual}");
            if (!result.Success) throw new InvalidOperationException(result.Message);
            if (stop.Task.IsCompleted) throw new InvalidOperationException(ending ?? "会话已停止。");
            if (overlay is not null) await overlay.ActivateAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Volatile.Write(ref application, result);
            notify?.Invoke(result);
            applied = true;
            Console.WriteLine($"会话：{session.Id:N}\n请求客户区：{layout.ClientArea}");
            Console.WriteLine("按 Ctrl+C 或运行 restore 恢复原窗口。");
            using var game = Process.GetProcessById(original.Identity.ProcessId);
            if (game.StartTime.ToUniversalTime().Ticks == original.Identity.ProcessStartUtcTicks)
            {
                using var exitWaits = new CancellationTokenSource();
                var gameExit = game.WaitForExitAsync(exitWaits.Token);
                var guardExit = guardian.WaitForExitAsync(exitWaits.Token);
                var finished = await Task.WhenAny(stop.Task, gameExit, guardExit);
                exitWaits.Cancel();
                ending ??= finished == gameExit ? "游戏已退出" : finished == guardExit ? "恢复组件已退出" : "已停止关灯";
            }
        }
        finally
        {
            try { overlay?.Dispose(); }
            catch (TimeoutException ex)
            {
                ending = ex.Message;
                if (!guardian.HasExited)
                {
                    // End this Host instead of restoring alongside a stuck window thread. The
                    // independent guardian already acknowledged the journal and watches the pipe.
                    lifetime.Cancel();
                    if (notify is null) Console.CancelKeyPress -= cancel;
                    guardianPipe.Dispose();
                    throw new IOException(ending + " 已交由独立恢复组件处理。", ex);
                }
                // Without a guardian, retain the independent recovery-worker fallback below.
            }
            if (ending is not null) Console.WriteLine(ending);
            try
            {
                if (guardianWriter is not null && !guardian.HasExited)
                {
                    await guardianWriter.WriteLineAsync("RESTORE");
                    using var replyDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    try
                    {
                        var response = await guardianReader!.ReadLineAsync(replyDeadline.Token);
                        if (response is not null) recovery = JsonSerializer.Deserialize<OperationResult>(response);
                    }
                    catch (OperationCanceledException) when (replyDeadline.IsCancellationRequested) { }
                }
                if (recovery is null)
                {
                    // Closing the connection makes a still-running guardian recover independently.
                    guardianPipe.Dispose();
                    using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await guardian.WaitForExitAsync(exitDeadline.Token);
                    if (File.Exists(SessionStore.ResultPath(session.Id, "recovery")))
                        recovery = JsonFiles.Read<OperationResult>(SessionStore.ResultPath(session.Id, "recovery"));
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
            {
                Console.Error.WriteLine("等待恢复组件：" + ex.Message);
            }
            if (recovery is null && guardian.HasExited)
            {
                // Guardian failure: acquire its lease before attempting an independent fallback.
                try
                {
                    using var recoveryLease = SessionStore.Lock("guardian.lock");
                    recovery = File.Exists(SessionStore.RecordPath(session.Id))
                        ? await WorkerRunner.RunAsync(session, "restore")
                        : new OperationResult(true, "恢复记录已由恢复组件完成清理。");
                    SessionStore.Complete(session, recovery);
                }
                catch (Exception ex) { recovery = new OperationResult(false, ex.Message); }
            }
            recovery ??= new OperationResult(false, "恢复组件仍在处理。请稍后通过 status 查看恢复记录。");
            // 仅记住成功使用过的画面缩放。游戏按目标尺寸运行时，设置界面会直接沿用窗口。
            var previous = applied && scaling == WindowScaling.ThumbnailOnly && recovery.Success && !recovery.TargetGone
                ? new PreviousProjection(original.Identity, original.ClientArea, layout.ClientArea, display.DeviceId,
                    original.Placement.ShowCommand == 3, original.IsTopmost)
                : null;
            try
            {
                JsonFiles.Write(SessionConnection.ReportPath, new SessionReport(session.Id, ending ?? "关灯会话结束", recovery, previous));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
            recovered.TrySetResult(recovery);
            Console.WriteLine(recovery.Message);
            // Allow a connected restore command to receive the result before cancellation.
            if (Volatile.Read(ref restoreClient) != 0)
            {
                try { await controlTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { }
            }
            lifetime.Cancel();
            try { await controlTask; }
            catch (OperationCanceledException) { }
            if (notify is null) Console.CancelKeyPress -= cancel;
            guardianWriter?.Dispose();
            guardianReader?.Dispose();
        }
        return (applied && recovery is { Success: true } ? 0 : 1,
            overlay?.RestoredFromGame == true ? original.Identity.ProcessId : 0);
    }

    private static async Task ServeControlAsync(ActiveSession active, Action requestRestore,
        Task<OperationResult> recovered, Func<string, ControlReply> control, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            using var pipe = WorkerRunner.Server(active.ControlPipeName);
            await pipe.WaitForConnectionAsync(cancellation);
            try
            {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                readDeadline.CancelAfter(TimeSpan.FromSeconds(3));
                var command = await reader.ReadLineAsync(readDeadline.Token);
                if (command != "StopAndRestore")
                {
                    ControlReply reply;
                    try { reply = control(command ?? ""); }
                    catch (InvalidOperationException ex) { reply = new(false, ex.Message); }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(reply).AsMemory(), readDeadline.Token);
                    continue;
                }
                requestRestore();
                var result = await recovered.WaitAsync(cancellation);
                using var replyDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                replyDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                await writer.WriteLineAsync(JsonSerializer.Serialize(result).AsMemory(), replyDeadline.Token);
                return;
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
        }
    }

    internal static async Task<int> RequestRestoreAsync()
    {
        if (!File.Exists(SessionStore.ActivePath)) throw new InvalidOperationException("没有活动会话。遗留恢复记录可通过 status 查看。");
        var active = JsonFiles.Read<ActiveSession>(SessionStore.ActivePath);
        if (!SessionStore.ProcessMatches(active.HostProcessId, active.HostStartUtcTicks))
            throw new InvalidOperationException($"原 Host 已退出；恢复组件可能正在处理。需要时运行 recover --session {active.Id:N}。");
        using var pipe = new NamedPipeClientStream(".", active.ControlPipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await pipe.ConnectAsync(3000, timeout.Token);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("StopAndRestore");
        var json = await reader.ReadLineAsync(timeout.Token);
        var result = json is null ? throw new IOException("Host 连接在返回恢复结果前结束。")
            : JsonSerializer.Deserialize<OperationResult>(json) ?? throw new IOException("恢复结果无效。");
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    internal static async Task<int> RecoverAsync(Guid id)
    {
        using var hostLease = SessionStore.Lock("host.lock");
        using var guardianLease = SessionStore.Lock("guardian.lock");
        var session = SessionStore.Read(id);
        if (SessionStore.ProcessMatches(session.HostProcessId, session.HostStartUtcTicks))
            throw new InvalidOperationException("会话 Host 仍在运行，请使用 restore。");
        var result = await WorkerRunner.RunAsync(session, "restore");
        SessionStore.Complete(session, result);
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }
}
