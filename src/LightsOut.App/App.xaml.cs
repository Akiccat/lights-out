using Microsoft.UI.Xaml;
using LightsOut.Core;
using LightsOut.Windows;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace LightsOut.App;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? listener;
    private MainWindow? window;
    internal static readonly string ReleaseVersion = typeof(App).Assembly.GetName().Version!.ToString(3);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint flags);

    public App()
    {
        ProductPaths.InitializeProcessDirectories();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DesktopCatalog.EnsurePhysicalCoordinates();
        if (SessionConnection.Current()?.Shrink == true) { Exit(); return; }
        using var identity = WindowsIdentity.GetCurrent();
        var key = "Local\\LightsOut.Settings." + identity.User!.Value;
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, key + ".show");
        while (true)
        {
            instance = new Mutex(false, key, out bool first);
            if (first) break;
            instance.Dispose();
            activation.Set();
            var running = RunningWindowVersion();
            if (running == null || running == ReleaseVersion ||
                MessageBoxW(0, $"当前打开的是 {running}，你启动的是 {ReleaseVersion}。\n\n请先保存并关闭 {running} 的窗口，再点「重试」打开 {ReleaseVersion}。点「取消」可继续使用 {running}。",
                    "Lights Out · 切换版本", 0x05u | 0x40u) != 4) // MB_RETRYCANCEL | MB_ICONINFORMATION, IDRETRY
            {
                activation.Dispose();
                Exit();
                return;
            }
        }
        if (SessionConnection.Current()?.Shrink == true) { instance.Dispose(); activation.Dispose(); Exit(); return; }
        window = new MainWindow();
        var queue = window.DispatcherQueue;
        listener = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => queue.TryEnqueue(() =>
        {
            if (window == null || SessionConnection.Current()?.Shrink == true) return;
            if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p &&
                p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) p.Restore();
            window.Activate();
        }), null, Timeout.Infinite, false);
        window.Closed += (_, _) => { listener.Unregister(null); activation.Dispose(); instance.Dispose(); window = null; };
        window.Activate();
        _ = SettingsLauncher.RaiseAfterRestoreAsync(WinRT.Interop.WindowNative.GetWindowHandle(window),
            () => WaitForDeactivationAsync(window));
    }

    private static Task WaitForDeactivationAsync(MainWindow owner)
    {
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnActivation(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) return;
            owner.Activated -= OnActivation;
            left.TrySetResult();
        }
        owner.Activated += OnActivation;
        return left.Task;
    }

    private static string? RunningWindowVersion()
    {
        using var self = Process.GetCurrentProcess();
        var peers = Process.GetProcessesByName(self.ProcessName);
        try
        {
            foreach (var peer in peers)
            {
                try
                {
                    if (peer.Id == self.Id || peer.SessionId != self.SessionId ||
                        !peer.MainWindowTitle.StartsWith("Lights Out · 关灯", StringComparison.Ordinal)) continue;
                    var path = peer.MainModule?.FileName;
                    if (path == null) continue;
                    var version = FileVersionInfo.GetVersionInfo(Path.Combine(Path.GetDirectoryName(path)!, "LightsOut.App.dll"));
                    return $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}";
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException) { }
            }
        }
        finally { foreach (var peer in peers) peer.Dispose(); }
        return null;
    }
}
