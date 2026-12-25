using System.Globalization;
using System.Text.RegularExpressions;

namespace ControllerMerger.Core.Updates;

/// <summary>
/// Versionsnummern der App. Release-Tags heißen "v1.4", die EXE trägt "1.4.0.0" – beides ist dieselbe Version.
/// Deshalb werden alle Versionen auf vier Stellen gebracht, fehlende Stellen zählen als 0.
/// </summary>
public static partial class AppVersion
{
    /// <summary>"v1.4", "1.4.0", "1.4.0.0" → 1.4.0.0. Alles andere, auch "v1.4-beta", ergibt null.</summary>
    public static Version? Parse(string? text)
    {
        if (text is null) return null;
        var m = Pattern().Match(text);
        if (!m.Success) return null;
        return new Version(Part(1), Part(2), Part(3), Part(4));

        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
    }

    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>Kurzform für Anzeige und Tags: "1.4", "1.4.2".</summary>
    public static string Display(Version version)
    {
        var v = Normalize(version);
        return v.Revision > 0 ? v.ToString(4) : v.Build > 0 ? v.ToString(3) : v.ToString(2);
    }

    [GeneratedRegex(@"\A[vV]?(\d{1,5})\.(\d{1,5})(?:\.(\d{1,5}))?(?:\.(\d{1,5}))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
