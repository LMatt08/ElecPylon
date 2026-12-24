using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using BaslerScope.Core;
using BaslerScope.Pylon;

namespace BaslerScope.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool mockRequested = e.Args.Any(arg => string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase));

        ICameraSource camera;
        bool isMockMode;
        string? sdkFallbackErrorType = null;
        string? startupNotice = null;

        if (mockRequested)
        {
            camera = new MockCameraSource();
            isMockMode = true;
        }
        else
        {
            try
            {
                camera = CreateBaslerSource();
                isMockMode = false;
            }
            catch (Exception ex) when (ex is DllNotFoundException or FileNotFoundException or BadImageFormatException or TypeInitializationException)
            {
                Exception root = ex is TypeInitializationException { InnerException: not null } tie
                    ? tie.InnerException
                    : ex;

                camera = new MockCameraSource();
                isMockMode = true;
                sdkFallbackErrorType = root.GetType().Name;
                startupNotice = $"Échec chargement SDK Basler pylon ({sdkFallbackErrorType}) — fallback mire actif : {root.Message}";
            }
        }

        var mainWindow = new MainWindow(camera, isMockMode, sdkFallbackErrorType, startupNotice);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ICameraSource CreateBaslerSource() => new BaslerCameraSource();
}
