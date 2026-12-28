namespace ControllerMerger.Core;

/// <summary>Woran die App einen verbundenen Controller wiedererkennt.</summary>
/// <param name="Key">
/// Schlüssel der Versionen bis 1.4: Gerätetyp plus Seriennummer oder Gerätepfad. Bei Xbox-Controllern steckt darin nur der
/// Platz (Spieler 1–4), den Windows bei jedem Verbinden neu vergibt. Dient noch als Rückfallebene und für alte Einträge.
/// </param>
/// <param name="Address">
/// Bluetooth-Adresse (<see cref="ParseAddress"/>). PlayStation- und Switch-Controller melden sie über Kabel und Bluetooth gleich.
/// </param>
/// <param name="DeviceId">
/// Geräteinstanz-ID von Windows: fest je Controller und Anschlussart, bei Controllern ohne eigene Nummer je USB-Buchse.
/// null, solange sie noch nicht ermittelt oder nicht eindeutig ist.
/// </param>
public sealed record PadIdentity(string Key, string? Address = null, string? DeviceId = null)
{
    private const string AddressPrefix = "bluetooth:";

    /// <summary>Die beste verfügbare Kennung für einen neuen Eintrag in den Einstellungen.</summary>
    public string Best => Address ?? DeviceId ?? Key;

    /// <summary>Steht dieser Controller unter einer seiner Kennungen in der Liste?</summary>
    public bool IsIn(IEnumerable<string> entries) => entries.Any(Matches);

    public bool Matches(string entry) => Same(entry, Key) || Same(entry, Address) || Same(entry, DeviceId);

    /// <summary>
    /// Ist dieser Controller noch nicht erkannt, und könnte er zu einem der Einträge gehören? Eine Bluetooth-Adresse ist
    /// sofort bekannt, die Geräteinstanz-ID erst kurz nach dem Verbinden.
    /// </summary>
    public bool MayBeIn(IEnumerable<string> entries) => Address is null && DeviceId is null && entries.Any(IsDeviceId);

    /// <summary>Erkennt eine Bluetooth-Adresse, wie SDL sie als Seriennummer liefert ("a0-b1-c2-d3-e4-f5").</summary>
    /// <returns>null, wenn es keine ist – auch bei Platzhaltern wie lauter Nullen, die manche Nachbauten melden.</returns>
    public static string? ParseAddress(string? serial)
    {
        if (serial is not { Length: 17 }) return null;
        for (int i = 0; i < serial.Length; i++)
            if (i % 3 == 2 ? serial[i] != '-' : !char.IsAsciiHexDigit(serial[i])) return null;
        return serial.Split('-').Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
            ? AddressPrefix + serial.ToUpperInvariant()
            : null;
    }

    /// <summary>
    /// Macht aus einem Eintrag bis Version 1.4 ("Gerätetyp|Adresse") die reine Adresse. Der Gerätetyp ist über Kabel und
    /// Bluetooth verschieden, der Eintrag galt deshalb nur für eine der beiden Verbindungen.
    /// </summary>
    public static string Upgrade(string entry) => ParseAddress(entry[(entry.IndexOf('|') + 1)..]) ?? entry;

    private static bool IsDeviceId(string entry) =>
        !entry.Contains('|') && !entry.StartsWith(AddressPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
