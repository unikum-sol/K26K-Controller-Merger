using ControllerMerger.Core;

namespace ControllerMerger.Services;

/// <summary>
/// Hält die aktuelle <see cref="AppSettings"/>-Instanz, benachrichtigt Abonnenten bei Änderungen
/// und speichert verzögert (300 ms), damit Slider-Bewegungen nicht hunderte Schreibvorgänge erzeugen.
/// </summary>
internal sealed class SettingsStore : IDisposable
{
    private readonly Timer _saveTimer;
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private bool _dirty;
    private bool _keepCopy;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "K26KControllerMerger", "settings.json");

    public string FilePath { get; }

    public AppSettings Current { get; }

    /// <summary>Wird auf dem Thread ausgelöst, der <see cref="Update"/> aufgerufen hat (UI-Thread).</summary>
    public event Action<AppSettings>? Changed;

    public SettingsStore(string? path = null, bool persist = true)
    {
        FilePath = path ?? DefaultPath;
        Current = persist ? AppSettings.Load(FilePath) : new AppSettings().Normalize();
        Persist = persist;
        _keepCopy = Current.IsUnread;
        if (_keepCopy) Log.Warn($"Einstellungen sind gesperrt – weiter mit Standardwerten. Vor dem Speichern kommt eine Kopie nach {FilePath}.bad.");
        _saveTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>false für Vorschau-/Screenshot-Modus: nichts wird auf die Platte geschrieben.</summary>
    public bool Persist { get; }

    public void Update(Action<AppSettings> mutate) => TryUpdate(s =>
    {
        mutate(s);
        return true;
    });

    /// <param name="mutate">Gibt zurück, ob sich etwas geändert hat; sonst wird weder gespeichert noch benachrichtigt.</param>
    public void TryUpdate(Func<AppSettings, bool> mutate)
    {
        lock (_gate)
        {
            if (!mutate(Current)) return;
            Current.Normalize();
            _dirty = true;
        }
        Changed?.Invoke(Current);
        if (Persist) _saveTimer.Change(300, Timeout.Infinite);
    }

    public void Flush()
    {
        if (!Persist) return;
        lock (_fileGate) // immer nur ein Schreibvorgang, in der richtigen Reihenfolge
        {
            string json;
            lock (_gate) // nur kurz: Auf den Datenträger zu warten würde die Oberfläche bremsen
            {
                if (!_dirty) return;
                json = Current.ToJson();
                _dirty = false;
            }
            if (_keepCopy) StateFile.KeepCopy(FilePath);
            _keepCopy = false;
            try { StateFile.Write(FilePath, json); }
            catch (Exception ex)
            {
                Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
                lock (_gate) _dirty = true;
            }
        }
    }

    public void Dispose()
    {
        _saveTimer.Dispose();
        Flush();
    }
}
