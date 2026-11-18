using Microsoft.UI.Xaml;

namespace LightsOut.App;

public partial class App : Application
{
    private Window? window;
    public App()
    {
        LightsOut.Core.ProductPaths.InitializeProcessDirectories();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.Activate();
    }
}
