using System.Diagnostics;

namespace ControllerMerger.Services;

/// <summary>Startet Windows neu, z. B. nach einer Treiberinstallation.</summary>
internal static class WindowsRestart
{
    /// <summary>Neustart auslösen. Die App startet danach von selbst wieder.</summary>
    public static void Now()
    {
        try
        {
            Autostart.ResumeAfterReboot();
            // Voller Pfad: Sonst würde zuerst eine "shutdown.exe" neben der eigenen EXE gestartet.
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            })?.Dispose();
        }
        catch (Exception ex) { Log.Error("Neustart auslösen", ex); }
    }
}
