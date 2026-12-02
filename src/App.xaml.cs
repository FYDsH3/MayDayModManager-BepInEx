using System.Configuration;
using System.Threading;
using System.Windows;

namespace MaydayModManager;

public partial class App : Application
{
    private Mutex? instance;
    private bool hasInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        instance = new Mutex(true, @"Local\MaydayModManager-28A1E6C8", out hasInstance);
        if (!hasInstance)
        {
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (hasInstance) instance!.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}

