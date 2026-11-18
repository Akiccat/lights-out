using Microsoft.UI.Xaml;
using LightsOut.Core;
using LightsOut.Windows;
using System.Security.Principal;

namespace LightsOut.App;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? listener;
    private MainWindow? window;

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
        instance = new Mutex(false, key, out bool first);
        if (!first) { activation.Set(); instance.Dispose(); activation.Dispose(); Exit(); return; }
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
    }
}
