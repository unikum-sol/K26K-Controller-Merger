using Microsoft.Win32;

namespace ControllerMerger.Services;

/// <summary>Autostart pro Benutzer über HKCU\...\Run (keine Admin-Rechte nötig).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ValueName = "K26K Controller Merger";

    /// <summary>Kennzeichnet Starts durch Windows: Läuft die App schon, soll sich dabei kein Fenster öffnen.</summary>
    public const string Argument = "--autostart";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, Command);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Autostart konnte nicht gesetzt werden", ex);
        }
    }

    /// <summary>Startet das Tool einmalig nach dem nächsten Neustart (nach der Treiberinstallation).</summary>
    public static void ResumeAfterReboot()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunOnceKey);
            key.SetValue(ValueName, Command);
        }
        catch (Exception ex)
        {
            Log.Error("RunOnce konnte nicht gesetzt werden", ex);
        }
    }
}
