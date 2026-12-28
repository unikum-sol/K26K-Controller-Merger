using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControllerMerger.Core;

/// <summary>
/// Hält fest, was die App selbst in HidHide eingetragen hat. Die Datei wird VOR jedem Schreibzugriff auf HidHide gespeichert:
/// Beim Beenden werden genau diese Einträge entfernt, nach einem Absturz oder Stromausfall holt das der nächste Start nach.
/// <para>Alte und neue Version übergeben sich bei einem Update diese Datei – die Namen darin dürfen sich nicht ändern.</para>
/// </summary>
public sealed class HideJournal
{
    /// <summary>Geräteinstanz-IDs, die die App versteckt hat.</summary>
    public IReadOnlyList<string> Blacklist { get; init; } = [];

    /// <summary>Programmpfade, die die App freigegeben hat (der eigene).</summary>
    public IReadOnlyList<string> Whitelist { get; init; } = [];

    /// <summary>Hat die App das Verstecken in HidHide eingeschaltet?</summary>
    public bool WeActivated { get; init; }

    [JsonIgnore]
    public bool IsEmpty => Blacklist.Count == 0 && Whitelist.Count == 0 && !WeActivated;

    /// <summary>
    /// Die Datei war da, aber unlesbar (etwa nach einem Stromausfall unter Version 1.4): Es kann Einträge der App in HidHide
    /// geben, von denen sie nichts mehr weiß (siehe <see cref="Recover"/>).
    /// </summary>
    [JsonIgnore]
    public bool IsDamaged { get; private init; }

    /// <exception cref="IOException">
    /// Die Datei ist gesperrt. Ihr Inhalt ist damit unbekannt, nicht leer – sie darf auf keinen Fall überschrieben werden.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">Kein Zugriff auf die Datei (sonst wie oben).</exception>
    public static HideJournal Load(string path)
    {
        if (StateFile.Read(path) is not { } json) return new();
        try
        {
            if (JsonSerializer.Deserialize(json, JournalJsonContext.Default.HideJournal) is { } j)
                return new() { Blacklist = Clean(j.Blacklist), Whitelist = Clean(j.Whitelist), WeActivated = j.WeActivated };
        }
        catch (JsonException) { }
        StateFile.KeepCopy(path);
        return new() { IsDamaged = true };
    }

    /// <summary>
    /// Ersatz für ein beschädigtes Journal: Welche Einträge in HidHide stammen wohl von der App? Im Zweifel lieber einer zu viel –
    /// er wird beim Beenden entfernt. Ein übersehener Controller bliebe dagegen für immer versteckt.
    /// </summary>
    /// <param name="active">Ist das Verstecken in HidHide eingeschaltet?</param>
    /// <param name="userHidden">Alle Geräteinstanz-IDs, die der Nutzer in der App versteckt hat.</param>
    /// <param name="ownPath">Eigener Programmpfad, wie HidHide ihn schreibt.</param>
    public static HideJournal Recover(IReadOnlyList<string> blacklist, IEnumerable<string> whitelist, bool active,
        IEnumerable<string> userHidden, string? ownPath)
    {
        var hidden = new HashSet<string>(userHidden, StringComparer.OrdinalIgnoreCase);
        // Zu einem versteckten Xbox-Controller gehört ein zweiter Eintrag, sein HID-Gerät. Welches das war, weiß Windows nur,
        // solange er verbunden ist – die Kennzeichnung "IG_" haben aber nur solche Geräte.
        bool xbox = hidden.Any(id => !HidePlanner.IsPreblockable(id));
        var own = blacklist.Where(id => hidden.Contains(id) || xbox && id.Contains("&IG_", StringComparison.OrdinalIgnoreCase)).ToList();
        return new()
        {
            Blacklist = Clean(own),
            Whitelist = Clean(whitelist.Where(path => string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase))),
            // Steht dort sonst nichts, hat wohl die App das Verstecken eingeschaltet, und Ausschalten macht nichts Fremdes sichtbar.
            WeActivated = active && own.Count == blacklist.Count,
        };
    }

    /// <summary>Speichert ausfallsicher. Ist nichts mehr eingetragen, wird die Datei gelöscht.</summary>
    /// <exception cref="IOException">Speichern nicht möglich (gesperrt, Datenträger voll).</exception>
    /// <exception cref="UnauthorizedAccessException">Kein Zugriff auf die Datei.</exception>
    public void Save(string path)
    {
        if (!IsEmpty) StateFile.Write(path, JsonSerializer.Serialize(this, JournalJsonContext.Default.HideJournal));
        else if (File.Exists(path)) File.Delete(path);
    }

    public bool SameAs(HideJournal other) => WeActivated == other.WeActivated &&
        Same(Blacklist, other.Blacklist) && Same(Whitelist, other.Whitelist);

    private static bool Same(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

    private static List<string> Clean(IEnumerable<string?>? entries) =>
        [.. (entries ?? []).OfType<string>().Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(HideJournal))]
internal partial class JournalJsonContext : JsonSerializerContext;
