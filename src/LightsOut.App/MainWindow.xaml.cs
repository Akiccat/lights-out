using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace LightsOut.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(640, 400));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
