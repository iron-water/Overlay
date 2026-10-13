using System.Threading;
using Microsoft.UI.Xaml;

namespace DesktopOverlay.Native;

public partial class App : Application
{
    private const string MutexName = @"Global\DesktopOverlayNative_21894";
    private Mutex? _singleInstanceMutex;
    private Microsoft.UI.Xaml.Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var openConfig = Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(arg => string.Equals(arg, "--config", StringComparison.OrdinalIgnoreCase));

        if (!openConfig)
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out var isNewInstance);
            if (!isNewInstance)
            {
                Exit();
                return;
            }
        }

        _window = openConfig
            ? new ConfigWindow()
            : new MainWindow();

        _window.Activate();
    }

}
