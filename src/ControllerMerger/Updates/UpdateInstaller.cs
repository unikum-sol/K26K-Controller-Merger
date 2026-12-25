using System.Diagnostics;
using ControllerMerger.Core;
using ControllerMerger.Core.Updates;
using ControllerMerger.Interop;
using ControllerMerger.Services;

namespace ControllerMerger.Updates;

/// <summary>Ein Update ist gescheitert; <see cref="TextKey"/> ist die verständliche Meldung, der Rest steht im Log.</summary>
internal sealed class UpdateException(string textKey, string details, Exception? inner = null) : Exception(details, inner)
{
    public string TextKey { get; } = textKey;
}

/// <summary>
/// Führt ein Update durch: laden → prüfen → Probestart → EXE tauschen → neue Version starten. Bis zum Tausch bleibt die
/// laufende App unberührt, und auch danach kehrt sie zur bisherigen EXE zurück, wenn die neue nicht startet.
/// Alle Schritte brauchen Zeit und gehören auf einen Hintergrund-Thread.
/// </summary>
internal sealed class UpdateInstaller(AppRelease release, Version current)
{
    private readonly ExeSwap _swap = new(Environment.ProcessPath!);

    /// <summary>Kann die App sich hier selbst aktualisieren? (Nein bei Entwicklungsständen und schreibgeschützten Ordnern.)</summary>
    public static bool IsPossible() =>
        ExtractionGuard.IsSingleFile && Environment.ProcessPath is { } exe && ExeSwap.IsPossible(exe);

    public async Task DownloadAsync(IProgress<double> progress, CancellationToken ct)
    {
        if (!IsPossible()) throw new UpdateException("UpErrFolder", "Ordner der EXE ist nicht beschreibbar");
        // Die geladene EXE und ihre entpackten Dateien (gut das Doppelte), mit etwas Reserve.
        foreach (var path in new[] { _swap.ExePath, Path.GetTempPath() }) EnsureSpace(path, release.Size * 4);
        _swap.CreateStaging();
        using var http = Downloader.CreateClient(ReleaseClient.UserAgent);
        await Downloader.ToFileAsync(http, UpdateSource.Download(release), _swap.StagedPath, release.Size, progress, ct);
    }

    public async Task VerifyAsync(CancellationToken ct)
    {
        var result = UpdateVerifier.Verify(_swap.StagedPath, release, current);
        if (result != UpdateVerification.Ok) throw new UpdateException("UpErrVerify", $"Prüfung der geladenen EXE: {result}");
        await SelfCheck.TestAsync(_swap.StagedPath, ct);
        Log.Info($"Update {AppVersion.Display(release.Version)}: SHA-256, Version und Probestart in Ordnung.");
    }

    /// <summary>Tauscht die EXE aus. Ab jetzt muss die App beendet und <see cref="PendingUpdate.StartNewVersion"/> aufgerufen werden.</summary>
    public PendingUpdate Apply()
    {
        try { _swap.Apply(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("UpErrSwap", "EXE austauschen", ex);
        }
        Log.Info($"Update {AppVersion.Display(release.Version)}: EXE ausgetauscht, Neustart folgt.");
        return new PendingUpdate(_swap);
    }

    /// <summary>Verwirft die geladene Datei (Abbruch oder Fehler).</summary>
    public void Discard() => _swap.DeleteStaging();

    private static void EnsureSpace(string path, long bytes)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return; } // z. B. Netzwerkpfad
        if (free < bytes) throw new UpdateException("UpErrSpace", $"Zu wenig Speicherplatz: {free >> 20} MB frei, {bytes >> 20} MB nötig");
    }
}

/// <summary>
/// Übergabe an die neue Version. Die alte wartet, bis die neue wirklich läuft (Tray-Symbol da, Engine gestartet), und
/// stellt andernfalls sich selbst wieder her.
/// </summary>
internal sealed class PendingUpdate(ExeSwap swap)
{
    /// <summary>Startargument der neuen Version nach einem Update.</summary>
    public const string UpdatedArgument = "--updated";

    /// <summary>Startargument der alten Version, wenn die neue nicht startete.</summary>
    public const string FailedArgument = "--update-failed";

    /// <summary>Zusätzlich, wenn das Einstellungsfenster offen war: wieder öffnen und das Ergebnis zeigen.</summary>
    public const string ShowArgument = "--show-updates";

    private const string ReadyEventName = @"Local\K26KControllerMerger.UpdateReady";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Als letzter Schritt beim Beenden aufrufen, wenn Mutex, virtueller Controller und Einstellungsdatei frei sind.
    /// </summary>
    /// <param name="showSettings">War das Einstellungsfenster offen?</param>
    /// <returns>false, wenn danach weder die neue noch die alte Version läuft.</returns>
    public bool StartNewVersion(bool showSettings)
    {
        // Die neue Version könnte Einstellungen schreiben, die diese hier nicht versteht → bei der Rückkehr zurücknehmen.
        string? settings = ReadSettings();
        try
        {
            if (NewVersionRuns(showSettings)) return true;
        }
        catch (Exception ex) { Log.Error("Neue Version starten", ex); }

        try
        {
            swap.Rollback();
            if (settings is not null) AppSettings.Write(SettingsStore.DefaultPath, settings);
            Log.Warn("Die neue Version startet nicht – die bisherige wurde wiederhergestellt.");
            Start(FailedArgument, showSettings).Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Bisherige Version wiederherstellen", ex);
            return false;
        }
    }

    private bool NewVersionRuns(bool showSettings)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName);
        ready.Reset();
        using var process = Start(UpdatedArgument, showSettings);
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < Timeout;)
        {
            if (ready.WaitOne(200)) return true;
            if (!process.HasExited) continue;
            Log.Warn($"Neue Version hat sich beim Start mit Code {process.ExitCode} beendet.");
            return process.ExitCode == 0; // 0 = normal beendet, etwa weil sie schon läuft
        }
        return true; // läuft, braucht aber länger (z. B. wartet sie auf eine Eingabe)
    }

    private Process Start(string result, bool showSettings)
    {
        var process = Process.Start(new ProcessStartInfo(swap.ExePath, showSettings ? $"{result} {ShowArgument}" : result)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(swap.ExePath)!,
        }) ?? throw new InvalidOperationException("Prozess wurde nicht gestartet.");
        Native.AllowSetForegroundWindow((uint)process.Id);
        return process;
    }

    /// <summary>Meldet der wartenden alten Version, dass diese hier läuft.</summary>
    public static void SignalReady()
    {
        try
        {
            using var ready = EventWaitHandle.OpenExisting(ReadyEventName);
            ready.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException) { }
    }

    private static string? ReadSettings()
    {
        try { return File.ReadAllText(SettingsStore.DefaultPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
