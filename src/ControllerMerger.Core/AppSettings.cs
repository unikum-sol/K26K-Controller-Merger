using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControllerMerger.Core.Updates;

namespace ControllerMerger.Core;

public enum ThemePreference { System = 0, Light = 1, Dark = 2 }

/// <summary>UI language. Not set (null) = follow the Windows display language.</summary>
public enum UiLanguage { German = 0, English = 1 }

/// <summary>
/// Persistente Benutzereinstellungen (JSON unter %APPDATA%\K26KControllerMerger\settings.json).
/// Fehlende Felder fallen auf Standardwerte zurück, ungültige Werte werden in
/// <see cref="Normalize"/> korrigiert – eine kaputte Datei darf den Start nie verhindern.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Erlaubte Abfrage-Intervalle in Millisekunden.</summary>
    public static readonly int[] PollingIntervals = [1, 2, 4, 8];

    public int StickDeadzonePercent { get; set; } = 8;
    public int TriggerDeadzonePercent { get; set; } = 4;
    [JsonConverter(typeof(LenientEnumConverter<StickMergeMode>))]
    public StickMergeMode StickMode { get; set; } = StickMergeMode.PerStick;
    public bool InvertLeftX { get; set; }
    public bool InvertLeftY { get; set; }
    public bool InvertRightX { get; set; }
    public bool InvertRightY { get; set; }
    public int PollingIntervalMs { get; set; } = 4;
    public bool RumbleEnabled { get; set; } = true;
    public bool Autostart { get; set; }
    [JsonConverter(typeof(LenientEnumConverter<ThemePreference>))]
    public ThemePreference Theme { get; set; } = ThemePreference.System;

    /// <summary>Explicitly chosen UI language; null = Windows display language.</summary>
    [JsonConverter(typeof(LenientNullableEnumConverter<UiLanguage>))]
    public UiLanguage? Language { get; set; }

    /// <summary>Wurde die Ersteinrichtung (ViGEmBus) einmal erfolgreich abgeschlossen?</summary>
    public bool SetupCompleted { get; set; }

    /// <summary>Geräteschlüssel der Controller, deren Eingaben NICHT übernommen werden.</summary>
    public List<string> DisabledDevices { get; set; } = [];

    /// <summary>
    /// Windows-Geräteinstanz-IDs der Controller, die per HidHide vor anderen Programmen versteckt werden
    /// (nur solange die App läuft).
    /// </summary>
    public List<string> HiddenDevices { get; set; } = [];

    /// <summary>Abstand der automatischen Update-Suche in Tagen, 0 = aus (siehe <see cref="UpdatePolicy.IntervalDays"/>).</summary>
    public int UpdateIntervalDays { get; set; } = UpdatePolicy.DefaultIntervalDays;

    /// <summary>Letzte erfolgreiche Update-Suche (ISO 8601, UTC). Als Text, damit ein kaputter Wert nicht die ganze Datei ungültig macht.</summary>
    public string? UpdateLastCheck { get; set; }

    /// <summary>Gefundene, noch nicht installierte neuere Version – der Hinweis bleibt so auch nach einem Neustart sichtbar.</summary>
    public string? UpdateAvailableVersion { get; set; }

    /// <summary>Version, über die schon per Windows-Meldung informiert wurde (jede genau einmal).</summary>
    public string? UpdateNotifiedVersion { get; set; }

    [JsonIgnore]
    public DateTimeOffset? LastUpdateCheck
    {
        get => DateTimeOffset.TryParse(UpdateLastCheck, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        set => UpdateLastCheck = value?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    public AppSettings Normalize()
    {
        StickDeadzonePercent = Math.Clamp(StickDeadzonePercent, 0, 40);
        TriggerDeadzonePercent = Math.Clamp(TriggerDeadzonePercent, 0, 40);
        if (!Enum.IsDefined(StickMode)) StickMode = StickMergeMode.PerStick;
        if (!Enum.IsDefined(Theme)) Theme = ThemePreference.System;
        if (Language is { } lang && !Enum.IsDefined(lang)) Language = null;
        if (!PollingIntervals.Contains(PollingIntervalMs)) PollingIntervalMs = 4;
        if (!UpdatePolicy.IntervalDays.Contains(UpdateIntervalDays)) UpdateIntervalDays = UpdatePolicy.DefaultIntervalDays;
        DisabledDevices = (DisabledDevices ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
        HiddenDevices = (HiddenDevices ?? []).Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return this;
    }

    public MergeOptions ToMergeOptions() => new()
    {
        StickDeadzone = StickDeadzonePercent / 100f,
        TriggerDeadzone = TriggerDeadzonePercent / 100f,
        StickMode = StickMode,
        Inversion = (InvertLeftX ? AxisInversion.LeftX : 0) | (InvertLeftY ? AxisInversion.LeftY : 0) |
                    (InvertRightX ? AxisInversion.RightX : 0) | (InvertRightY ? AxisInversion.RightY : 0),
    };

    public AppSettings Clone() => FromJson(ToJson());

    public string ToJson() => JsonSerializer.Serialize(this, SettingsJsonContext.Default.AppSettings);

    public static AppSettings FromJson(string json) => TryParse(json) ?? new AppSettings().Normalize();

    private static AppSettings? TryParse(string json)
    {
        try { return (JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings) ?? new()).Normalize(); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Lädt die Einstellungen; fehlende oder defekte Dateien ergeben Standardwerte. Eine defekte Datei bleibt als
    /// "settings.json.bad" erhalten, weil das nächste Speichern sie sonst überschreiben würde.
    /// </summary>
    public static AppSettings Load(string path)
    {
        // Ist die Datei nur kurz gesperrt (Virenscanner, Datensicherung), wird gewartet: Mit Standardwerten weiterzumachen
        // hieße, die echten Einstellungen beim nächsten Speichern zu verlieren.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) break;
                if (TryParse(File.ReadAllText(path)) is { } settings) return settings;
                File.Copy(path, path + ".bad", overwrite: true);
                break;
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
        }
        return new AppSettings().Normalize();
    }

    /// <summary>
    /// Atomar speichern (temp-Datei + Replace), damit ein Absturz nie eine halbe Datei hinterlässt. Der Inhalt wird vor
    /// dem Umbenennen auf den Datenträger geschrieben – nach einem Stromausfall wäre die Datei sonst eventuell leer.
    /// </summary>
    public void Save(string path) => Write(path, ToJson());

    /// <inheritdoc cref="Save"/>
    public static void Write(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
        {
            stream.Write(Encoding.UTF8.GetBytes(json));
            stream.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// Liest Aufzählungswerte nachsichtig: Ein unbekannter Name (etwa aus einer neueren App-Version, zu der man zurückgekehrt
/// ist) ergibt den Standardwert, statt alle Einstellungen zu verwerfen.
/// </summary>
internal sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ReadOrNull(ref reader) ?? default;

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    internal static T? ReadOrNull(ref Utf8JsonReader reader)
    {
        string? text = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number when reader.TryGetInt32(out int n) => n.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        reader.Skip(); // Objekte und Listen ganz überlesen; einfache Werte sind schon gelesen
        return Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : null;
    }
}

/// <inheritdoc cref="LenientEnumConverter{T}"/>
internal sealed class LenientNullableEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        LenientEnumConverter<T>.ReadOrNull(ref reader);

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value is { } v) writer.WriteStringValue(v.ToString());
        else writer.WriteNullValue();
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;
