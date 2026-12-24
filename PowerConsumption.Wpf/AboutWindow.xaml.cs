using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace PowerConsumption.Wpf;

/// <summary>Version, build time, copyright and credits. The texts are in the XAML; only the version is filled in here.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        // An .ico holds several sizes and WPF would pick a small one; take the largest so it is sharp at 64 px.
        var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/app.ico"),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        AppIcon.Source = decoder.Frames.MaxBy(f => f.PixelWidth);

        VersionText.Text = BuildInfo.Display;
        CopyrightText.Text = BuildInfo.Copyright;
    }

    internal const string RepoUrl = "https://github.com/kreaton/PowerConsumption";

    /// <summary>Checks GitHub releases through Velopack and offers to install a newer version.</summary>
    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (!Updater.IsAvailable)
        {
            UpdateStatus.Text = "Updates only work in the installed app.";
            return;
        }

        // This window can be closed while it waits for GitHub, so it holds on to the main window.
        Window mainWindow = Owner;
        UpdateButton.IsEnabled = false;
        UpdateStatus.Text = "Checking…";
        try
        {
            if (await Updater.DownloadLatestAsync() is not { } update)
            {
                UpdateStatus.Text = "You have the latest version.";
                return;
            }

            if (Updater.IsAnotherCopyRunning())
            {
                UpdateStatus.Text = $"Version {update.Version} is ready. It installs when you close all open copies of the app.";
                return;
            }

            UpdateStatus.Text = $"Version {update.Version} is ready. It installs when you close the app.";
            var answer = MessageBox.Show(this,
                $"Version {update.Version} is ready. Do you want to restart the app and install it now?\n\nIf you choose No, it installs when you close the app.",
                "Update available", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
                Updater.CloseAndInstall(mainWindow);
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = "Update failed: " + ex.Message;
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    /// <summary>Opens a credit link in the default browser (WPF hyperlinks do nothing on their own outside a Frame).</summary>
    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
