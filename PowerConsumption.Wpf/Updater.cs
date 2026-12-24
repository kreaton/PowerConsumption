using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Velopack;
using Velopack.Sources;

namespace PowerConsumption.Wpf;

/// <summary>
/// The only place that checks, downloads and installs updates, so the background check at startup and
/// "Check for updates" can't get in each other's way: they share one download, and the installer is started once,
/// after the app has closed. Call it from the UI thread only.
/// </summary>
internal static class Updater
{
    private static UpdateManager? _manager;
    private static Task<VelopackAsset?> _download = Task.FromResult<VelopackAsset?>(null);
    private static bool _restartAfterInstall;

    /// <summary>False when run from Visual Studio or a build folder: there is nothing to update then.</summary>
    public static bool IsAvailable => _manager != null;

    /// <summary>Starts checking and downloading without waiting. Call after VelopackApp.Build().Run().</summary>
    public static void Start(string releasesUrl, bool prerelease = false)
    {
        var manager = new UpdateManager(new GithubSource(releasesUrl, accessToken: null, prerelease: prerelease));
        if (!manager.IsInstalled) return;

        _manager = manager;
        _ = DownloadLatestAsync();      // a failure (offline, GitHub unreachable) is ignored here: the next start tries again
    }

    /// <summary>
    /// Downloads the newest version and returns it, or null if there is none. Joins a download that is already
    /// running. Throws if GitHub can't be reached or the download fails.
    /// </summary>
    public static Task<VelopackAsset?> DownloadLatestAsync()
    {
        if (_manager is not { } manager) return Task.FromResult<VelopackAsset?>(null);

        if (_download.IsCompleted)
        {
            _download = Task.Run(async () =>
            {
                if (await manager.CheckForUpdatesAsync() is not { } update) return null;
                await manager.DownloadUpdatesAsync(update);      // returns right away if it was downloaded before
                return update.TargetFullRelease;
            });
        }
        return _download;
    }

    /// <summary>
    /// Closes the main window the normal way, so its settings are saved. Once the app has closed,
    /// <see cref="InstallOnExit"/> installs the update and starts the app again.
    /// </summary>
    public static void CloseAndInstall(Window mainWindow)
    {
        _restartAfterInstall = true;
        mainWindow.Close();
    }

    /// <summary>
    /// Call when the app has closed. Hands a finished download to Velopack's installer, which waits for this process to exit.
    /// Not while another copy is open, because the installer would close it: the last one to close installs,
    /// or else Velopack does at the next start. An unfinished download starts over at the next start.
    /// </summary>
    public static void InstallOnExit()
    {
        if (_manager == null || !_download.IsCompleted || IsAnotherCopyRunning()) return;

        try
        {
            if (_manager.UpdatePendingRestart is { } downloaded)
                _manager.WaitExitThenApplyUpdates(downloaded, silent: !_restartAfterInstall, restart: _restartAfterInstall);
        }
        catch (Exception)
        {
            // Never stop the app from closing over an update
        }
    }

    /// <summary>
    /// True if another process runs from this same exe. Velopack closes every process in the install folder
    /// when it installs, without asking, so nothing may be installed then.
    /// </summary>
    public static bool IsAnotherCopyRunning()
    {
        using var self = Process.GetCurrentProcess();
        bool found = false;
        foreach (Process process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
            {
                if (process.Id == self.Id) continue;
                try
                {
                    found |= string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
                }
                catch (InvalidOperationException)
                {
                    // It has just closed.
                }
                catch (Win32Exception)
                {
                    found = true;      // no access (started as administrator): assume it is a copy
                }
            }
        }
        return found;
    }
}
