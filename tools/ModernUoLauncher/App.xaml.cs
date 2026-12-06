using System.Windows;
using ModernUoLauncher.Services;

namespace ModernUoLauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // A staged launcher build replaces this executable and starts a fresh
        // process; the old one must exit without creating any window.
        if (SelfUpdater.TryApplyStaged(e.Args))
        {
            Shutdown();
            return;
        }

        SelfUpdater.CleanupAfterUpdate();

        base.OnStartup(e);

        MainWindow window = new();
        MainWindow = window;
        window.Show();
    }
}
