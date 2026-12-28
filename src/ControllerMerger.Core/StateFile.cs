using System.Text;

namespace ControllerMerger.Core;

/// <summary>Liest und schreibt die kleinen Dateien, in denen sich die App etwas merkt (Einstellungen, HidHide-Journal).</summary>
public static class StateFile
{
    private const int Attempts = 20;
    private const int RetryMs = 100;

    /// <summary>
    /// Liest die Datei. Ist sie nur kurz gesperrt (Virenscanner, Datensicherung), wird bis zu zwei Sekunden gewartet:
    /// Sie dann für leer zu halten hieße, ihren Inhalt beim nächsten Speichern zu verlieren.
    /// </summary>
    /// <returns>null, wenn es die Datei nicht gibt.</returns>
    /// <exception cref="IOException">Die Datei bleibt gesperrt oder ist nicht lesbar.</exception>
    /// <exception cref="UnauthorizedAccessException">Kein Zugriff auf die Datei.</exception>
    public static string? Read(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (IOException) when (attempt < Attempts) { Thread.Sleep(RetryMs); }
        }
    }

    /// <summary>
    /// Atomar speichern (temp-Datei + Umbenennen), damit ein Absturz nie eine halbe Datei hinterlässt. Der Inhalt wird vor
    /// dem Umbenennen auf den Datenträger geschrieben – nach einem Stromausfall wäre die Datei sonst eventuell leer.
    /// </summary>
    /// <exception cref="IOException">Speichern nicht möglich (Datenträger voll, Datei länger gesperrt).</exception>
    /// <exception cref="UnauthorizedAccessException">Kein Zugriff, oder die Datei ist länger gesperrt.</exception>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        FileMover.Move(tmp, path, replace: true);
    }

    /// <summary>Hebt eine unlesbare Datei als "….bad" auf, weil das nächste Speichern sie überschreibt.</summary>
    public static void KeepCopy(string path)
    {
        try { File.Copy(path, path + ".bad", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nur zur Fehlersuche */ }
    }
}
