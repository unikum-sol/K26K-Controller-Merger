using Microsoft.Win32;

namespace ControllerMerger.Services;

/// <summary>Autostart pro Benutzer über HKCU\...\Run (keine Admin-Rechte nötig).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";

    /// <summary>Hier merkt sich Windows, was im Task-Manager oder in den Windows-Einstellungen abgeschaltet wurde.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private const string ValueName = "K26K Controller Merger";

    /// <summary>Kennzeichnet Starts durch Windows: Läuft die App schon, soll sich dabei kein Fenster öffnen.</summary>
    public const string Argument = "--autostart";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    public static bool IsEnabled() =>
        string.Equals(Read(RunKey) as string, Command, StringComparison.OrdinalIgnoreCase);

    public static void Set(bool enabled) => Write(RunKey, enabled ? Command : null);

    /// <summary>
    /// Wurde der Start im Task-Manager oder in den Windows-Einstellungen abgeschaltet? Windows übergeht den Eintrag dann,
    /// auch wenn er gelöscht und neu angelegt wird.
    /// </summary>
    public static bool IsBlocked() =>
        Read(ApprovedKey) is byte[] { Length: > 0 } state && (state[0] & 1) != 0; // ungerade = abgeschaltet

    /// <summary>Hebt diese Sperre auf. Nur aufrufen, wenn der Nutzer den Autostart in der App ausdrücklich einschaltet!</summary>
    public static void Unblock() => Write(ApprovedKey, null);

    /// <summary>Der Start nach dem Neustart ist nur vorgemerkt, weil gerade ein Installer offen ist.</summary>
    private static bool _provisional;

    /// <summary>
    /// Startet die App einmalig nach dem nächsten Neustart (Treiberinstallation) – auch dann, wenn der Autostart aus ist.
    /// </summary>
    /// <param name="provisional">
    /// Nur für den Fall, dass ein Installer Windows selbst neu startet. War der Start schon vorgemerkt, bleibt es dabei.
    /// </param>
    public static void ResumeAfterReboot(bool provisional = false)
    {
        _provisional = provisional && (_provisional || !WillResume());
        Write(RunOnceKey, Command);
    }

    /// <summary>Ist der einmalige Start nach dem nächsten Neustart vorgemerkt?</summary>
    public static bool WillResume() => Read(RunOnceKey) is not null;

    /// <summary>Nimmt den einmaligen Start zurück, wenn doch kein Neustart nötig ist.</summary>
    public static void CancelResume()
    {
        _provisional = false;
        Write(RunOnceKey, null);
    }

    /// <summary>
    /// Wie <see cref="CancelResume"/>, aber nur, wenn der Start bloß wegen eines offenen Installers vorgemerkt ist. Ohne das
    /// käme eine App, die der Nutzer währenddessen beendet hat, beim nächsten Anmelden von selbst wieder.
    /// </summary>
    public static void CancelProvisionalResume()
    {
        if (_provisional) CancelResume();
    }

    private static object? Read(string path)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValue(ValueName);
        }
        catch (Exception ex)
        {
            Log.Error($"Autostart konnte nicht gelesen werden ({path})", ex);
            return null;
        }
    }

    /// <summary>Schreibt den eigenen Eintrag; null löscht ihn.</summary>
    private static void Write(string path, string? value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            if (value is not null) key.SetValue(ValueName, value);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error($"Autostart konnte nicht geändert werden ({path})", ex);
        }
    }
}
