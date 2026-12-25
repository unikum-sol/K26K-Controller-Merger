using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ControllerMerger.Core.Updates;

/// <summary>
/// Tauscht die laufende EXE gegen eine neue aus, ohne Hilfsprogramm und ohne Administratorrechte.
/// <para>
/// Windows lässt eine laufende EXE nicht überschreiben oder löschen. Hat die Datei aber einen zweiten Namen (Hardlink),
/// darf der erste in einem einzigen Schritt auf die neue Datei umgesetzt werden: Unter dem Programmpfad liegt dadurch
/// jederzeit eine vollständige EXE, auch bei Absturz oder Stromausfall. Die alte bleibt unter ihrem zweiten Namen
/// erhalten, bis die neue Version läuft – der Tausch lässt sich also zurücknehmen.
/// </para>
/// </summary>
public sealed partial class ExeSwap(string exePath)
{
    private const string OldSuffix = ".old-";
    private const string StagingSuffix = ".update-";

    // Virenscanner und der Explorer halten frische EXE-Dateien manchmal kurz offen → einige Male wiederholen.
    private const int Attempts = 10;
    private const int RetryDelayMs = 200;

    // Eindeutig, damit eine noch benutzte alte Datei (App läuft in einer zweiten Windows-Sitzung) nicht im Weg ist.
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];

    public string ExePath { get; } = Path.GetFullPath(exePath);

    /// <summary>Hier liegt die bisherige EXE nach dem Tausch.</summary>
    public string OldPath => ExePath + OldSuffix + _id;

    /// <summary>Ordner für die neue EXE, direkt neben der bisherigen: gleiches Laufwerk, das Verschieben ist nur ein Umbenennen.</summary>
    public string StagingDirectory => ExePath + StagingSuffix + _id;

    /// <summary>
    /// Die neue EXE heißt schon hier wie die bisherige. .NET entpackt sie nach %TEMP%\.net\&lt;Dateiname&gt;, und die beim
    /// Selbsttest entpackten Dateien werden so beim ersten richtigen Start wiederverwendet.
    /// </summary>
    public string StagedPath => Path.Combine(StagingDirectory, Path.GetFileName(ExePath));

    /// <summary>
    /// Darf die EXE hier ausgetauscht werden? Das wird ausprobiert, Rechtelisten allein sagen wenig aus. Beides ist nötig:
    /// eine Datei neben der EXE anlegen (in C:\ dürfen Benutzer nur Ordner anlegen) und die EXE selbst umbenennen.
    /// </summary>
    public static bool IsPossible(string exePath)
    {
        try
        {
            string full = Path.GetFullPath(exePath);
            string probe = full + StagingSuffix + "probe-" + Guid.NewGuid().ToString("N")[..8];
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            using var handle = CreateFileW(full, AccessDelete, ShareAll, 0, OpenExisting, 0, 0);
            return !handle.IsInvalid;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public void CreateStaging() => Directory.CreateDirectory(StagingDirectory);

    /// <summary>Setzt die neue EXE an den Platz der bisherigen. Bei einem Fehler bleibt die bisherige, wo sie ist.</summary>
    public void Apply()
    {
        if (!File.Exists(StagedPath)) throw new FileNotFoundException("Die neue EXE fehlt.", StagedPath);
        if (!TryReplaceKeepingLink())
        {
            // FAT-Laufwerke und manche Netzlaufwerke kennen keine Hardlinks → zwei Umbenennungen.
            Retry(() => Move(ExePath, OldPath, replace: false));
            try { Retry(() => Move(StagedPath, ExePath, replace: false)); }
            catch (Exception)
            {
                Retry(() => Move(OldPath, ExePath, replace: false));
                throw;
            }
        }
        DeleteStaging();
    }

    private bool TryReplaceKeepingLink()
    {
        if (!CreateHardLinkW(OldPath, ExePath, 0)) return false;
        try
        {
            Retry(() => Move(StagedPath, ExePath, replace: true));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Try(() => File.Delete(OldPath)); // entfernt nur den zweiten Namen
            return false;
        }
    }

    /// <summary>Stellt die bisherige EXE wieder her, wenn die neue nicht startet.</summary>
    public void Rollback()
    {
        if (!File.Exists(OldPath)) throw new FileNotFoundException("Die bisherige EXE fehlt.", OldPath);
        Retry(() => Move(OldPath, ExePath, replace: true));
    }

    public void DeleteStaging() => Try(() =>
    {
        if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, recursive: true);
    });

    /// <summary>
    /// Löscht Überreste früherer Updates neben der EXE. Was noch benutzt wird, bleibt bis zum nächsten Mal liegen.
    /// Ordner mit einer neuen EXE bleiben eine Stunde unangetastet – dort könnte gerade ein Update laufen.
    /// </summary>
    /// <returns>true, wenn nichts mehr übrig ist.</returns>
    public static bool CleanUp(string exePath, DateTime utcNow)
    {
        string full = Path.GetFullPath(exePath);
        string dir = Path.GetDirectoryName(full)!, name = Path.GetFileName(full);
        bool clean = true;
        foreach (var file in Directory.GetFiles(dir, name + OldSuffix + "*"))
            clean &= Try(() => File.Delete(file));
        foreach (var staging in Directory.GetDirectories(dir, name + StagingSuffix + "*"))
            clean &= utcNow - Directory.GetLastWriteTimeUtc(staging) > TimeSpan.FromHours(1) &&
                     Try(() => Directory.Delete(staging, recursive: true));
        return clean;
    }

    private static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < Attempts && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(RetryDelayMs);
            }
        }
    }

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Umbenennen, das erst zurückkehrt, wenn es auf dem Datenträger steht. Bewusst nicht File.Replace: Das überträgt die
    /// Internet-Kennzeichnung der alten Datei auf die neue, und Windows würde beim nächsten Autostart vor ihr warnen.
    /// </summary>
    private static void Move(string from, string to, bool replace)
    {
        if (MoveFileExW(from, to, MoveWriteThrough | (replace ? MoveReplaceExisting : 0))) return;
        int error = Marshal.GetLastPInvokeError();
        string message = new Win32Exception(error).Message;
        throw error == ErrorAccessDenied ? new UnauthorizedAccessException(message) : new IOException(message);
    }

    // ------------------------------------------------------------------ Win32

    private const uint AccessDelete = 0x00010000;
    private const uint ShareAll = 1 | 2 | 4; // lesen, schreiben, löschen
    private const uint OpenExisting = 3;
    private const uint MoveReplaceExisting = 1;
    private const uint MoveWriteThrough = 8;
    private const int ErrorAccessDenied = 5;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkW(string newName, string existingName, nint security);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string from, string to, uint flags);
}
