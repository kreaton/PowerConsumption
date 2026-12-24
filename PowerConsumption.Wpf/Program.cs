using Velopack;

namespace PowerConsumption.Wpf;

/// <summary>Entry point. Replaces WPF's generated Main so Velopack can run first.</summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Must be the first thing to run: handles Velopack's install/update/uninstall hooks
        // and may exit the process. Don't swallow exceptions here.
        // It installs an update that was downloaded earlier, but not while another copy is open: that would close it.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(!Updater.IsAnotherCopyRunning())
            .Run();

        // Check GitHub for a newer version in the background; it installs after the app closes.
        Updater.Start(AboutWindow.RepoUrl);

        var app = new App();
        app.InitializeComponent();
        app.Run(new MainWindow());

        Updater.InstallOnExit();
    }
}
