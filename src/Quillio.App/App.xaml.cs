using System.IO;
using System.Windows;
using Quillio.App.Services;

namespace Quillio.App;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.IsPrimary)
        {
            var pathToForward = e.Args.FirstOrDefault(File.Exists);
            _singleInstance.SendToPrimaryAsync(pathToForward).GetAwaiter().GetResult();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;

        _singleInstance.StartListening(message =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                window.BringToFront();
                if (!string.IsNullOrWhiteSpace(message) && File.Exists(message))
                    await window.OpenFileFromExternalAsync(message);
            });
        });

        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }
}
