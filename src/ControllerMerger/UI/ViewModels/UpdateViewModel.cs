using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using ControllerMerger.Core.Updates;
using ControllerMerger.Services;
using ControllerMerger.Updates;

namespace ControllerMerger.UI.ViewModels;

/// <summary>
/// Abschnitt "Updates" in den Einstellungen und Hinweis in Popup und Seitenleiste. Zeigt immer genau einen Zustand:
/// aktuell, Suche läuft, neue Version, Fortschritt, Erfolg oder Fehler.
/// </summary>
internal sealed class UpdateViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IUpdateSource? _source;

    /// <param name="showUpdates">Öffnet die Einstellungen beim Abschnitt "Updates".</param>
    public UpdateViewModel(SettingsStore store, IUpdateSource? source, Action showUpdates)
    {
        _store = store;
        _source = source;
        CheckCommand = new RelayCommand(() => _ = _source?.CheckAsync());
        InstallCommand = new RelayCommand(() => _ = _source?.InstallAsync());
        CancelCommand = new RelayCommand(() => _source?.Cancel());
        ShowCommand = new RelayCommand(showUpdates);
        InstallFromHintCommand = new RelayCommand(() =>
        {
            showUpdates(); // dort ist der Fortschritt zu sehen
            if (ShowInstall) _ = _source?.InstallAsync();
        });
        OpenNotesCommand = new RelayCommand(() => OpenPage(ReleaseFeed.PageFor(Available ?? Current)));
        OpenPageCommand = new RelayCommand(() => OpenPage(ReleaseFeed.LatestPage));
        // Voller Pfad: Sonst würde zuerst eine "explorer.exe" neben der eigenen EXE gestartet.
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        OpenFolderCommand = new RelayCommand(() => Open(new ProcessStartInfo(explorer, $"/select,\"{Environment.ProcessPath}\"")));
        if (_source is not null) _source.Changed += Refresh;
    }

    public ICommand CheckCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ShowCommand { get; }
    public ICommand InstallFromHintCommand { get; }
    public ICommand OpenNotesCommand { get; }
    public ICommand OpenPageCommand { get; }
    public ICommand OpenFolderCommand { get; }

    private UpdateStage Stage => _source?.Stage ?? UpdateStage.Idle;
    private bool Idle => Stage == UpdateStage.Idle;
    private Version Current => _source?.Current ?? UpdateService.InstalledVersion;
    private Version? Available => _source?.Available;
    private string AvailableText => Available is { } v ? AppVersion.Display(v) : "";
    private bool CanInstall => _source?.CanInstall ?? true;
    private bool InstallFailed => ErrorKey is not null && _source!.InstallFailed;
    private bool JustUpdated => Idle && ErrorKey is null && _source?.JustUpdated == true;

    /// <summary>Ein Fehler bei der automatischen Suche ist unwichtig, solange schon eine neue Version bereitsteht.</summary>
    private string? ErrorKey => Idle && _source is { ErrorKey: { } key } s && (s.InstallFailed || s.Available is null) ? key : null;

    // ------------------------------------------------------------------ Hinweis in Popup und Seitenleiste

    /// <summary>Eine neue Version ist da oder wird gerade installiert.</summary>
    public bool HasUpdate => Available is not null;

    public string HintTitle => Idle && !InstallFailed ? Loc.F("UpHint", AvailableText) : Title;

    public string HintDetail => Stage == UpdateStage.Downloading && _source!.Size > 0
        ? MegabytesText
        : HintCanInstall ? Loc.T("UpRestartHint")
        : Loc.F("UpInstalled", AppVersion.Display(Current));

    /// <summary>Fußzeile der Seitenleiste. Neben dem Hinweis auf eine neue Version muss klar sein, welche installiert ist.</summary>
    public string InstalledText => Loc.F(HasUpdate ? "UpInstalled" : "Version", AppVersion.Display(Current));

    /// <summary>Vorgelesener Name des Knopfs, dessen Beschriftung allein ("Aktualisieren") zu wenig sagt.</summary>
    public string HintActionName => Loc.F("UpInstallName", AvailableText);

    /// <summary>Direkt aus dem Popup starten – sonst führt der Knopf nur zu den Einstellungen.</summary>
    public bool HintCanInstall => ShowInstall && !InstallFailed;

    // ------------------------------------------------------------------ Abschnitt "Updates"

    public string Title => Stage switch
    {
        UpdateStage.Checking => Loc.T("UpChecking"),
        UpdateStage.Downloading => Loc.F("UpDownloading", AvailableText),
        UpdateStage.Verifying => Loc.F("UpVerifying", AvailableText),
        UpdateStage.Waiting => Loc.F("UpWaiting", AvailableText),
        UpdateStage.Restarting => Loc.F("UpRestarting", AvailableText),
        _ when InstallFailed => Loc.T("UpFailed"),
        _ when ErrorKey is not null => Loc.T("UpCheckFailed"),
        _ when HasUpdate => Loc.F("UpAvailable", AvailableText),
        _ => Loc.F("UpCurrent", AppVersion.Display(Current)),
    };

    public string Detail => Stage switch
    {
        UpdateStage.Checking => Loc.F("UpCheckingDetail", AppVersion.Display(Current)),
        UpdateStage.Downloading => _source!.Size > 0 ? Loc.F("UpDownloadDetail", MegabytesText) : Loc.T("UpDownloadStarting"),
        UpdateStage.Verifying => Loc.T("UpVerifyingDetail"),
        UpdateStage.Waiting => Loc.T("UpWaitingDetail"),
        UpdateStage.Restarting => Loc.T("UpRestartingDetail"),
        _ when InstallFailed => Loc.T(ErrorKey!),
        _ when ErrorKey is { } key => LastCheckText is { } last ? $"{Loc.T(key)}\n{Loc.F("UpLastSuccess", last)}" : Loc.T(key),
        _ when HasUpdate => Loc.T(CanInstall ? "UpAvailableDetail" : "UpErrFolder"),
        _ when JustUpdated => Loc.T("UpDone"),
        _ => LastCheckText is { } last ? Loc.F("UpLatest", last) : Loc.T("UpNever"),
    };

    private string MegabytesText
    {
        get
        {
            const double mb = 1024 * 1024;
            long size = _source!.Size;
            return Loc.F("UpMegabytes", Math.Round(_source.Progress * size / mb), Math.Round(size / mb));
        }
    }

    /// <summary>"heute, 16:05", "gestern, 09:12" oder das Datum; null, wenn noch nie gesucht wurde.</summary>
    private string? LastCheckText
    {
        get
        {
            if (_source?.LastCheck?.ToLocalTime() is not { } last) return null;
            string clock = last.ToString("t", CultureInfo.CurrentCulture);
            return (DateTime.Today - last.Date).Days switch
            {
                0 => Loc.F("UpToday", clock),
                1 => Loc.F("UpYesterday", clock),
                _ => last.ToString("d", CultureInfo.CurrentCulture),
            };
        }
    }

    public BadgeKind Kind =>
        ErrorKey is not null ? BadgeKind.Warning
        : !Idle || HasUpdate ? BadgeKind.Accent
        : JustUpdated || _source?.LastCheck is not null ? BadgeKind.Success
        : BadgeKind.Neutral;

    /// <summary>Symbol je Zustand – die Farbe allein trägt nie die Bedeutung.</summary>
    public string Icon => Kind switch
    {
        BadgeKind.Warning => "\uE7BA",                                                               // Warndreieck
        BadgeKind.Success => "\uE73E",                                                               // Häkchen
        BadgeKind.Accent when Stage is UpdateStage.Idle or UpdateStage.Downloading => "\uE896",      // Herunterladen
        BadgeKind.Accent when Stage == UpdateStage.Waiting => "\uE823",                              // Uhr
        _ => "\uE895",                                                                               // Kreispfeile
    };

    // Genau ein Knopf je Zustand, dazu höchstens ein Link.
    public bool ShowCheck => Idle && !HasUpdate && !InstallFailed;
    public bool ShowInstall => Idle && HasUpdate && CanInstall;
    public bool ShowOpenPage => Idle && HasUpdate && !CanInstall;
    public bool ShowCancel => Stage is UpdateStage.Downloading or UpdateStage.Verifying or UpdateStage.Waiting;
    public string InstallText => Loc.T(InstallFailed ? "BtnRetry" : "UpInstall");

    public bool ShowNotesLink => ErrorKey is null && ShowInstall || JustUpdated;
    public bool ShowPageLink => ErrorKey is not null and not "UpErrOffline" && !ShowOpenPage; // ohne Verbindung hilft auch die Seite nicht
    public bool ShowFolderLink => ShowOpenPage;

    public bool ShowProgress => Stage is not (UpdateStage.Idle or UpdateStage.Waiting);
    public double Progress => _source?.Progress ?? 0;
    public bool Indeterminate => Stage != UpdateStage.Downloading || Progress <= 0;

    /// <summary>Abstand der automatischen Suche in Tagen, 0 = aus.</summary>
    public int IntervalDays
    {
        get => _store.Current.UpdateIntervalDays;
        set
        {
            if (_store.Current.UpdateIntervalDays == value) return;
            _store.Update(s => s.UpdateIntervalDays = value);
            Raise();
        }
    }

    /// <summary>Alle Texte und Zustände neu berechnen (Zustand, Sprache oder Tag haben sich geändert).</summary>
    public void Refresh() => Raise(string.Empty);

    private static void OpenPage(Uri page) => Open(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });

    private static void Open(ProcessStartInfo target)
    {
        try { Process.Start(target)?.Dispose(); }
        catch (Exception ex) { Log.Error($"{target.FileName} öffnen", ex); }
    }
}
