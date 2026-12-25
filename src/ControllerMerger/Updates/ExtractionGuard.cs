using ControllerMerger.Services;
using Microsoft.Win32.SafeHandles;

namespace ControllerMerger.Updates;

/// <summary>
/// Die veröffentlichte EXE enthält alle DLLs und entpackt sie beim Start nach %TEMP%\.net\&lt;Name&gt;\&lt;Kennung&gt;.
/// Die Datenträgerbereinigung von Windows löscht dort nach einigen Tagen alles, was gerade nicht benutzt wird – auch DLLs,
/// die erst später gebraucht werden, etwa für die Update-Suche. Deshalb hält die App ihre Dateien offen.
/// </summary>
internal static class ExtractionGuard
{
    private const string MainAssembly = "K26KControllerMerger.dll";
    private const string DeleteSuffix = ".delete";

    // Statisch, sonst würde die Speicherbereinigung die Handles schließen.
    private static readonly List<SafeFileHandle> Handles = [];

    /// <summary>Läuft die veröffentlichte Einzeldatei? (Entwicklungsstände liegen als viele Dateien neben ihrer EXE.)</summary>
    public static bool IsSingleFile { get; } =
        Environment.ProcessPath is { } exe && !string.Equals(Path.GetDirectoryName(exe),
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);

    /// <summary>Hält alle entpackten Dateien offen, bis die App endet. Dauert nur wenige Millisekunden.</summary>
    public static void HoldFiles()
    {
        if (!IsSingleFile) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
            {
                try { Handles.Add(File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* einzelne Datei ist nicht kritisch */ }
            }
        }
        catch (Exception ex) { Log.Error("Entpackte Dateien offen halten", ex); }
    }

    /// <summary>
    /// Entfernt entpackte Dateien früherer Versionen (je rund 160 MB). Gelöscht werden nur Nachbarordner des eigenen, die
    /// nachweislich zu dieser App gehören; was noch benutzt wird, lässt sich nicht umbenennen und bleibt liegen.
    /// </summary>
    public static void RemoveOldVersions()
    {
        if (!IsSingleFile) return;
        var own = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        if (own.Parent is not { } parent) return;
        foreach (var dir in parent.GetDirectories())
        {
            try
            {
                if (string.Equals(dir.Name, own.Name, StringComparison.OrdinalIgnoreCase) ||
                    dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                bool marked = dir.Name.EndsWith(DeleteSuffix, StringComparison.Ordinal);
                if (!marked)
                {
                    if (!File.Exists(Path.Combine(dir.FullName, MainAssembly))) continue;
                    // Ein gerade entpackter Ordner könnte zu einem laufenden Update gehören.
                    if (DateTime.UtcNow - dir.CreationTimeUtc < TimeSpan.FromMinutes(10)) continue;
                    dir.MoveTo(dir.FullName + DeleteSuffix);
                }
                dir.Delete(recursive: true);
                Log.Info($"Entpackte Dateien einer früheren Version entfernt ({dir.Name}).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* noch in Benutzung */ }
        }
    }
}
