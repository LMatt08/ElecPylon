using System.Windows;
using BaslerScope.Core;

namespace BaslerScope.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool mockRequested = e.Args.Any(arg => string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase));

        // Jalon 1 : MockCameraSource systématique (--mock explicite ou fallback).
        ICameraSource camera = new MockCameraSource();
        var mainWindow = new MainWindow(camera, isMockFallback: !mockRequested);
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
