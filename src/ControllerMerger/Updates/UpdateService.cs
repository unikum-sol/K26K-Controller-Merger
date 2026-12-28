using System.Net.Http;
using System.Windows.Threading;
using ControllerMerger.Core;
using ControllerMerger.Core.Updates;
using ControllerMerger.Interop;
using ControllerMerger.Services;
using ControllerMerger.Setup;

namespace ControllerMerger.Updates;

/// <summary><c>Waiting</c>: Die neue Version ist bereit, der Neustart wartet auf das Ende eines Vollbild-Programms.</summary>
public enum UpdateStage { Idle, Checking, Downloading, Verifying, Waiting, Restarting }

/// <summary>Was die Oberfläche über Updates wissen muss (Echtbetrieb: <see cref="UpdateService"/>).</summary>
internal interface IUpdateSource
{
    UpdateStage Stage { get; }

    /// <summary>Fortschritt des Downloads, 0–1.</summary>
    double Progress { get; }

    /// <summary>Die laufende Version.</summary>
    Version Current { get; }

    /// <summary>Neuere Version, die installiert werden kann, sonst null.</summary>
    Version? Available { get; }

    /// <summary>Größe der neuen EXE in Bytes; 0, solange sie in dieser Sitzung noch nicht abgefragt wurde.</summary>
    long Size { get; }

    /// <summary>false: Die App kann sich in ihrem Ordner nicht selbst ersetzen, es bleibt nur die Release-Seite.</summary>
    bool CanInstall { get; }

    /// <summary>Lokalisierungsschlüssel des letzten Fehlers, sonst null.</summary>
    string? ErrorKey { get; }

    /// <summary>Betrifft der Fehler eine Installation (und nicht nur die Suche)?</summary>
    bool InstallFailed { get; }

    /// <summary>Die laufende Version wurde gerade durch ein Update installiert.</summary>
    bool JustUpdated { get; }

    /// <summary>Letzte erfolgreiche Suche.</summary>
    DateTimeOffset? LastCheck { get; }

    event Action? Changed;

    Task CheckAsync();
    Task InstallAsync();
    void Cancel();
}

/// <summary>
/// Sucht nach neuen Versionen und installiert sie auf Knopfdruck. Läuft auf dem UI-Thread, alles Langsame wird
/// ausgelagert – dadurch gibt es immer nur einen Vorgang zur selben Zeit.
/// <list type="bullet">
/// <item>Automatisch gesucht wird im eingestellten Abstand, frühestens eine Minute nach dem Start. Ein Zeitgeber prüft
///       stündlich, ob eine Suche fällig ist – das übersteht Standby und lange Laufzeiten.</item>
/// <item>Scheitert die automatische Suche, versucht sie es eine Stunde später wieder; zu sehen ist das nur in den
///       Einstellungen.</item>
/// <item>Vor dem Laden wird das Release immer frisch abgefragt, falls es inzwischen ersetzt oder zurückgezogen wurde.</item>
/// </list>
/// </summary>
internal sealed class UpdateService : IUpdateSource, IDisposable
{
    private static readonly TimeSpan FirstTick = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TickInterval = TimeSpan.FromHours(1);

    /// <summary>So lange ist "Suche nach Updates" mindestens zu sehen, sonst wirkt ein Klick auf "Jetzt suchen" folgenlos.</summary>
    private static readonly TimeSpan MinimumCheckTime = TimeSpan.FromMilliseconds(800);

    private static readonly TimeSpan FullScreenPoll = TimeSpan.FromSeconds(1);

    private readonly SettingsStore _store;
    private readonly Func<Version, bool> _notify;
    private readonly Action<PendingUpdate> _restart;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _cts;
    private UpdateInstaller? _installer;
    private Task _step = Task.CompletedTask;
    private string? _loggedError;
    private bool _disposed;

    /// <param name="notify">Zeigt die Windows-Meldung zu einer neuen Version; false, wenn sie gerade stören würde.</param>
    /// <param name="restart">Beendet die App, damit die neue Version übernehmen kann.</param>
    public UpdateService(SettingsStore store, Func<Version, bool> notify, Action<PendingUpdate> restart)
    {
        _store = store;
        _notify = notify;
        _restart = restart;

        // Eine schon früher gefundene Version bleibt nach einem Neustart sichtbar, bis sie installiert ist.
        if (AppVersion.Parse(S.UpdateAvailableVersion) is { } known)
        {
            if (UpdatePolicy.IsNewer(known, Current)) SetAvailable(known, 0);
            else _store.Update(s => s.UpdateAvailableVersion = null);
        }

        _timer = new DispatcherTimer { Interval = FirstTick };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public static Version InstalledVersion { get; } =
        AppVersion.Normalize(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0));

    private AppSettings S => _store.Current;

    public UpdateStage Stage { get; private set; }
    public double Progress { get; private set; }
    public Version Current => InstalledVersion;
    public Version? Available { get; private set; }
    public long Size { get; private set; }
    public bool CanInstall { get; private set; } = true;
    public string? ErrorKey { get; private set; }
    public bool InstallFailed { get; private set; }
    public bool JustUpdated { get; private set; }
    public DateTimeOffset? LastCheck => S.LastUpdateCheck;

    public event Action? Changed;

    /// <summary>Nach dem Start mit <see cref="PendingUpdate.UpdatedArgument"/>.</summary>
    public void ReportUpdated()
    {
        JustUpdated = true;
        Changed?.Invoke();
    }

    /// <summary>Nach dem Start mit <see cref="PendingUpdate.FailedArgument"/>: Die neue Version lief nicht.</summary>
    public void ReportFailed() => SetError("UpErrStart", install: true);

    // ------------------------------------------------------------------ Suchen

    private async void OnTick(object? sender, EventArgs e)
    {
        try
        {
            _timer.Interval = TickInterval;
            if (Stage == UpdateStage.Idle) await Task.Run(RemoveLeftovers);
            if (UpdatePolicy.IsDue(S.UpdateIntervalDays, S.LastUpdateCheck, DateTimeOffset.Now)) await CheckAsync(automatic: true);
            NotifyIfNew();
        }
        catch (Exception ex) { Log.Error("Automatische Update-Suche", ex); }
    }

    /// <summary>Alte EXE und entpackte Dateien des letzten Updates. Erst nach einer Minute: Dann läuft diese Version sicher.</summary>
    private static void RemoveLeftovers()
    {
        try
        {
            DriverInstaller.RemoveLeftovers();
            if (!ExtractionGuard.IsSingleFile) return;
            ExeSwap.CleanUp(Environment.ProcessPath!, DateTime.UtcNow);
            ExtractionGuard.RemoveOldVersions();
        }
        catch (Exception ex) { Log.Error("Reste früherer Updates entfernen", ex); }
    }

    public Task CheckAsync() => CheckAsync(automatic: false);

    private async Task CheckAsync(bool automatic)
    {
        if (Stage != UpdateStage.Idle || _disposed) return;
        var ct = Begin(UpdateStage.Checking);
        try
        {
            await Task.WhenAll(FetchAsync(ct), automatic ? Task.CompletedTask : Task.Delay(MinimumCheckTime, ct));
            // Wer selbst sucht, sieht das Ergebnis schon – keine zusätzliche Windows-Meldung.
            if (!automatic && Available is { } found) MarkNotified(found);
        }
        catch (OperationCanceledException) { }
        catch (UpdateException ex)
        {
            if (!automatic || ex.TextKey != _loggedError) Log.Warn($"Update-Suche: {ex.Message} {ex.InnerException?.Message}".TrimEnd());
            _loggedError = ex.TextKey;
            SetError(ex.TextKey, install: false);
        }
        catch (Exception ex)
        {
            Log.Error("Update-Suche", ex);
            SetError("UpErrAnswer", install: false);
        }
        finally { End(); }
    }

    /// <summary>Fragt das neueste Release ab und merkt sich das Ergebnis.</summary>
    /// <returns>Das Release, wenn es neuer ist als diese Version, sonst null.</returns>
    private async Task<AppRelease?> FetchAsync(CancellationToken ct)
    {
        AppRelease? release = await ReleaseClient.GetLatestAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (!UpdatePolicy.IsNewer(release.Version, Current)) release = null;

        if (release is not null && release.Version != Available) Log.Info($"Neue Version gefunden: {AppVersion.Display(release.Version)}");
        SetAvailable(release?.Version, release?.Size ?? 0);
        _loggedError = null;
        _store.Update(s =>
        {
            s.LastUpdateCheck = DateTimeOffset.UtcNow;
            s.UpdateAvailableVersion = release is null ? null : AppVersion.Display(release.Version);
        });
        return release;
    }

    private void SetAvailable(Version? version, long size)
    {
        Available = version;
        Size = size;
        CanInstall = version is null || UpdateInstaller.IsPossible();
    }

    private void NotifyIfNew()
    {
        if (Stage != UpdateStage.Idle || _disposed || S.UpdateIntervalDays == 0) return;
        if (UpdatePolicy.ShouldNotify(Available, Current, S.UpdateNotifiedVersion) && _notify(Available!)) MarkNotified(Available!);
    }

    private void MarkNotified(Version version) => _store.Update(s => s.UpdateNotifiedVersion = AppVersion.Display(version));

    // ------------------------------------------------------------------ Installieren

    public async Task InstallAsync()
    {
        if (Stage != UpdateStage.Idle || Available is null || _disposed) return;
        var ct = Begin(UpdateStage.Downloading);
        PendingUpdate? pending = null;
        try
        {
            if (await FetchAsync(ct) is not { } release) return; // inzwischen zurückgezogen
            Changed?.Invoke();

            var installer = _installer = new UpdateInstaller(release, Current);
            var progress = new Progress<double>(OnProgress);
            await (_step = Task.Run(() => installer.DownloadAsync(progress, ct), ct));
            SetStage(UpdateStage.Verifying);
            await (_step = Task.Run(() => installer.VerifyAsync(ct), ct));
            await WaitForFullScreenAsync(ct);

            SetStage(UpdateStage.Restarting); // ab hier kein Abbrechen mehr
            pending = await Task.Run(() =>
            {
                _store.Flush();
                return installer.Apply();
            });
        }
        catch (OperationCanceledException) { Log.Info("Update abgebrochen."); }
        catch (HttpRequestException ex)
        {
            Log.Error("Update laden", ex);
            SetError("ErrDownload", install: true);
        }
        catch (UpdateException ex)
        {
            Log.Error("Update", ex);
            SetError(ex.TextKey, install: true);
        }
        catch (Exception ex)
        {
            Log.Error("Update", ex);
            SetError("UpErrSwap", install: true);
        }
        finally
        {
            if (pending is null)
            {
                if (_installer is { } failed) await Task.Run(failed.Discard);
                _installer = null;
                End();
            }
        }
        if (pending is not null) _restart(pending);
    }

    /// <summary>Wer inzwischen im Vollbild spielt, soll seinen Controller nicht mitten im Spiel verlieren.</summary>
    private async Task WaitForFullScreenAsync(CancellationToken ct)
    {
        while (Native.IsFullScreenActive())
        {
            if (Stage != UpdateStage.Waiting)
            {
                Log.Info("Update bereit, der Neustart wartet auf das Ende des Vollbilds.");
                SetStage(UpdateStage.Waiting);
            }
            await Task.Delay(FullScreenPoll, ct);
        }
        ct.ThrowIfCancellationRequested();
    }

    private void OnProgress(double value)
    {
        // Kommt pro Datenpaket; für die Anzeige genügen Schritte von einem halben Prozent.
        if (Stage != UpdateStage.Downloading || value < 1 && value - Progress < 0.005) return;
        Progress = value;
        Changed?.Invoke();
    }

    public void Cancel()
    {
        if (Stage is UpdateStage.Downloading or UpdateStage.Verifying or UpdateStage.Waiting) _cts?.Cancel();
    }

    // ------------------------------------------------------------------ Zustand

    private CancellationToken Begin(UpdateStage stage)
    {
        ErrorKey = null;
        InstallFailed = false;
        JustUpdated = false;
        Progress = 0;
        _cts = new CancellationTokenSource();
        SetStage(stage);
        return _cts.Token;
    }

    private void End()
    {
        _cts?.Dispose();
        _cts = null;
        SetStage(UpdateStage.Idle);
    }

    private void SetError(string key, bool install)
    {
        ErrorKey = key;
        InstallFailed = install;
        Changed?.Invoke();
    }

    private void SetStage(UpdateStage stage)
    {
        Stage = stage;
        if (!_disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (_installer is null || Stage == UpdateStage.Restarting) return;

        // Beenden mitten im Download oder Probestart: Die Fortsetzung auf dem UI-Thread läuft nicht mehr, also hier aufräumen.
        _cts?.Cancel();
        try { _step.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _installer.Discard();
    }
}
