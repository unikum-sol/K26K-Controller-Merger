namespace ControllerMerger.Core.Updates;

/// <summary>Wann wird gesucht, wann gemeldet? Reine Entscheidungen ohne Uhr, Netzwerk oder Oberfläche.</summary>
public static class UpdatePolicy
{
    /// <summary>Wählbare Abstände in Tagen: aus, täglich, wöchentlich, monatlich.</summary>
    public static readonly int[] IntervalDays = [0, 1, 7, 30];

    public const int DefaultIntervalDays = 7;

    /// <summary>
    /// Ist die nächste automatische Suche fällig? Es zählen Kalendertage: "Täglich" heißt beim ersten Start an einem
    /// neuen Tag, nicht erst nach vollen 24 Stunden. Liegt die letzte Suche in der Zukunft (Uhr verstellt), ist sie fällig.
    /// </summary>
    public static bool IsDue(int intervalDays, DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        if (intervalDays <= 0) return false;
        if (lastCheck is not { } last) return true;
        int days = (now.ToLocalTime().Date - last.ToLocalTime().Date).Days;
        return days < 0 || days >= intervalDays;
    }

    public static bool IsNewer(Version candidate, Version current) =>
        AppVersion.Normalize(candidate) > AppVersion.Normalize(current);

    /// <summary>Über jede neue Version wird genau einmal benachrichtigt, auch über Neustarts hinweg.</summary>
    public static bool ShouldNotify(Version? available, Version current, string? lastNotified) =>
        available is not null && IsNewer(available, current) &&
        (AppVersion.Parse(lastNotified) is not { } notified || IsNewer(available, notified));
}
