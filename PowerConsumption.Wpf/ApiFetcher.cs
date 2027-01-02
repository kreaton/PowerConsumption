using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace PowerConsumption.Wpf;

/// <summary>Runs the MultiApiFetcher script (Load-ElectricityData.ps1) that fills electricity_db.</summary>
internal static class ApiFetcher
{
    private const string ScriptVariable = "POWERCONSUMPTION_FETCHER";

    // The path comes in an environment variable, so no character in it needs escaping. The window closes
    // by itself after a good run, and stays open after a problem so the messages can be read.
    private const string Command =
        $"$code = 1; try {{ & $env:{ScriptVariable}; $code = $LASTEXITCODE }} catch {{ Write-Host $_ -ForegroundColor Red }}; " +
        "if ($code) { Read-Host 'Press Enter to close' }; exit $code";

    /// <summary>
    /// Runs <paramref name="script"/> in a console window of its own and returns its exit code. Uses
    /// PowerShell 7, or Windows PowerShell where that is not installed.
    /// </summary>
    public static async Task<int> RunAsync(string script)
    {
        using var process = Start("pwsh.exe", script) ?? Start("powershell.exe", script)
            ?? throw new InvalidOperationException("PowerShell was not found.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    /// <summary>Null when <paramref name="shell"/> is not installed.</summary>
    private static Process? Start(string shell, string script)
    {
        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(script)!,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-Command", Command }
        };
        info.Environment[ScriptVariable] = script;
        try
        {
            return Process.Start(info);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 2)    // file not found
        {
            return null;
        }
    }
}
