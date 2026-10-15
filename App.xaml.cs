using System.Threading;
using Microsoft.UI.Xaml;

namespace DesktopOverlay.Native;

public partial class App : Application
{
    private const string MutexName = @"Global\DesktopOverlayNative_21894";
    private Mutex? _singleInstanceMutex;
    private readonly List<Microsoft.UI.Xaml.Window> _windows = [];

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToList();
        var openConfig = cmdArgs
            .Any(arg => string.Equals(arg, "--config", StringComparison.OrdinalIgnoreCase));
        var withConfig = cmdArgs
            .Any(arg => string.Equals(arg, "--with-config", StringComparison.OrdinalIgnoreCase));

        // Overlay must stay single-instance. --config alone (config-only) doesn't take the
        // mutex so it can be opened while the overlay is already running. --with-config
        // launches the overlay too, so it does take the mutex.
        var needsMutex = !openConfig || withConfig;
        if (needsMutex)
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out var isNewInstance);
            if (!isNewInstance)
            {
                Exit();
                return;
            }
        }

        if (withConfig)
        {
            _windows.Add(new MainWindow());
            _windows.Add(new ConfigWindow());
        }
        else
        {
            _windows.Add(openConfig ? new ConfigWindow() : new MainWindow());
        }

        foreach (var window in _windows)
        {
            window.Activate();
        }
    }
}
