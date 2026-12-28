using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using ControllerMerger.Core;
using ControllerMerger.Engine;
using ControllerMerger.HidHide;
using ControllerMerger.Services;
using ControllerMerger.Setup;
using ControllerMerger.Updates;

namespace ControllerMerger.UI.ViewModels;

/// <summary>
/// Gemeinsames ViewModel für Status-Popup und Einstellungsfenster.
/// Status kommt aus <see cref="EngineSnapshot"/>s, Einstellungen werden direkt im <see cref="SettingsStore"/> geändert.
/// </summary>
internal sealed class MainViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private EngineSnapshot _snapshot = EngineSnapshot.Initial;
    private DriverInfo _driver = new(DriverStatus.Unknown, null, "");
    private readonly IHideSource? _hide;
    private readonly Action? _unblockAutostart;

    public MainViewModel(SettingsStore store, Action openSettings, Action exit, Action? repairDriver = null,
        IHideSource? hide = null, IUpdateSource? updates = null, Action? showUpdates = null, Action? unblockAutostart = null)
    {
        _store = store;
        _hide = hide;
        _unblockAutostart = unblockAutostart;
        Updates = new UpdateViewModel(store, updates, showUpdates ?? openSettings);
        InstallHidHideCommand = new RelayCommand(() => _ = InstallHidHideAsync());
        RestartWindowsCommand = new RelayCommand(() =>
        {
            var answer = System.Windows.MessageBox.Show(Loc.T("HhRestartConfirm"), Loc.T("HhRestartButton"),
                System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.Cancel);
            if (answer == System.Windows.MessageBoxResult.OK) WindowsRestart.Now();
        });
        OpenSettingsCommand = new RelayCommand(openSettings);
        ExitCommand = new RelayCommand(exit);
        RepairDriverCommand = new RelayCommand(() => repairDriver?.Invoke(), () => repairDriver is not null);
        Loc.Changed += OnLanguageChanged;
        OpenLogCommand = new RelayCommand(() => Open(File.Exists(Log.FilePath) ? Log.FilePath : Log.Directory));
        OpenLicensesCommand = new RelayCommand(() => Open(Path.Combine(AppContext.BaseDirectory, "licenses")));
    }

    /// <summary>Öffnet eine Datei oder einen Ordner so, wie es ein Doppelklick im Explorer täte.</summary>
    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Error($"Öffnen von {path}", ex); }
    }

    public ICommand OpenSettingsCommand { get; }
    public ICommand ExitCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand OpenLicensesCommand { get; }
    public ICommand RepairDriverCommand { get; }
    public ICommand InstallHidHideCommand { get; }
    public ICommand RestartWindowsCommand { get; }

    public UpdateViewModel Updates { get; }

    public ObservableCollection<PadViewModel> Pads { get; } = [];

    // ------------------------------------------------------------------ Status
    // Grundsatz (Design-Council R1): jede Information genau einmal, Zustände ehrlich und widerspruchsfrei.

    private int PadCount => _snapshot.Pads.Count;
    private int ActiveCount => _snapshot.ActivePadCount;
    private bool Connected => _snapshot.State == EngineState.Running && _snapshot.VirtualSlot >= 0;

    public bool HasPads => Pads.Count > 0;
    public bool HasActivePads => ActiveCount > 0;

    /// <summary>Treiber- oder Engine-Problem: Listen ausblenden, genau eine Meldung + eine Handlung zeigen.</summary>
    public bool HasProblem => _snapshot.State is EngineState.DriverMissing or EngineState.NoFreeSlot or EngineState.Error;
    public bool ShowContent => !HasProblem;
    public bool CanRepair => _snapshot.State == EngineState.DriverMissing;

    public string ProblemTitle => Loc.T(_snapshot.State switch
    {
        EngineState.DriverMissing => "ProblemDriverTitle",
        EngineState.NoFreeSlot => "ProblemSlotTitle",
        _ => "ProblemStoppedTitle",
    });

    public string ProblemText => _snapshot.State switch
    {
        EngineState.DriverMissing => Loc.T("ProblemDriverText"),
        EngineState.NoFreeSlot => Loc.T("ProblemSlotText"),
        _ => _snapshot.Message ?? Loc.T("ProblemUnknownText"),
    };

    public string StatusText => _snapshot.State switch
    {
        EngineState.DriverMissing or EngineState.Error => Loc.T("StError"),
        EngineState.NoFreeSlot => Loc.T("StWaiting"),
        EngineState.Running when _snapshot.VirtualSlot < 0 => Loc.T("StConnecting"),
        EngineState.Running when ActiveCount > 0 => Loc.T("StActive"),
        EngineState.Running when PadCount > 0 => Loc.T("StPaused"),
        EngineState.Running => Loc.T("StReady"),
        _ => Loc.T("StStarting"),
    };

    public BadgeKind StatusKind => _snapshot.State switch
    {
        EngineState.DriverMissing or EngineState.Error => BadgeKind.Danger,
        EngineState.NoFreeSlot => BadgeKind.Warning,
        EngineState.Running when _snapshot.VirtualSlot < 0 => BadgeKind.Warning,
        EngineState.Running when ActiveCount > 0 => BadgeKind.Success,
        _ => BadgeKind.Neutral,
    };

    /// <summary>Kurzform für den Popup-Kopf: "2 von 3 Controllern aktiv".</summary>
    public string HeaderSummary => _snapshot.State switch
    {
        EngineState.Running when PadCount == 0 => Loc.T("HdWaiting"),
        EngineState.Running when ActiveCount == 0 => Loc.T("HdAllPaused"),
        EngineState.Running when ActiveCount == PadCount => ActiveCount == 1 ? Loc.T("HdOneActive") : Loc.F("HdNActive", ActiveCount),
        EngineState.Running => Loc.F("HdSomeActive", ActiveCount, PadCount),
        _ when HasProblem => Loc.T("HdNoVirtual"), // die Folge – die Ursache steht direkt darunter
        _ => Loc.T("HdStarting"),
    };

    /// <summary>Was Spiele sehen – in Laiensprache ("Spieler 2" statt "XInput-Slot 1").</summary>
    public string VirtualDetail => _snapshot.State switch
    {
        EngineState.Running when Connected => Loc.F("VdVisibleAs", _snapshot.VirtualSlot + 1),
        EngineState.Running => Loc.T("VdConnecting"),
        EngineState.Starting => Loc.T("VdStarting"),
        _ => Loc.T("VdNone"),
    };

    public string PlayerText => Connected ? Loc.F("Player", _snapshot.VirtualSlot + 1) : "–";

    public string PadsSummary => PadCount switch
    {
        0 => Loc.T("PsNone"),
        1 => Loc.T("PsOne"),
        var n => Loc.F("PsN", n),
    };

    public string RateText => _snapshot.RateHz > 0 ? $"{_snapshot.RateHz:0} Hz" : "–";

    public string DriverVersionText => _driver.IsOk
        ? _driver.Version ?? Loc.T("DrvInstalled")
        : _driver.Status switch
        {
            DriverStatus.NotInstalled => Loc.T("DrvNotInstalled"),
            DriverStatus.VersionMismatch => Loc.T("DrvOutdated"),
            DriverStatus.AccessFailed => Loc.T("DrvInactive"),
            _ => Loc.T("DrvUnknown"),
        };

    public bool DriverOk => _driver.IsOk;

    public string SdlVersionText => _snapshot.SdlVersion;

    public void Update(EngineSnapshot snapshot)
    {
        _snapshot = snapshot;

        // Pads abgleichen (Reihenfolge = Verbindungsreihenfolge, stabile Instanzen → kein Flackern).
        for (int i = Pads.Count - 1; i >= 0; i--)
            if (!snapshot.Pads.Any(p => p.InstanceId == Pads[i].Id))
                Pads.RemoveAt(i);
        foreach (var p in snapshot.Pads)
        {
            var vm = Pads.FirstOrDefault(x => x.Id == p.InstanceId);
            if (vm is null)
            {
                vm = new PadViewModel(p.InstanceId, SetPadEnabled, SetPadHidden);
                Pads.Add(vm);
            }
            vm.Update(p, _hide?.Get(p.InstanceId), HideStatus, S);
        }
        for (int i = 0; i < Pads.Count; i++) Pads[i].IsFirst = i == 0;

        foreach (var name in StatusProperties) Raise(name);
        foreach (var name in HideProperties) Raise(name);
    }

    public void UpdateDriver(DriverInfo driver)
    {
        _driver = driver;
        Raise(nameof(DriverVersionText));
        Raise(nameof(DriverOk));
    }

    private static readonly string[] StatusProperties =
    [
        nameof(HasPads), nameof(HasActivePads), nameof(HasProblem), nameof(ShowContent), nameof(CanRepair),
        nameof(ProblemTitle), nameof(ProblemText), nameof(StatusText), nameof(StatusKind), nameof(HeaderSummary),
        nameof(VirtualDetail), nameof(PlayerText), nameof(PadsSummary), nameof(RateText), nameof(SdlVersionText),
    ];

    private void SetPadEnabled(PadIdentity pad, bool enabled) => _store.Update(s => PadPreferences.SetPaused(s, pad, !enabled));

    private void SetPadHidden(PadIdentity pad, bool hidden) => _store.Update(s => PadPreferences.SetHidden(s, pad, hidden));

    // ------------------------------------------------------------------ Verstecken (HidHide)

    private InstallPhase? _hidePhase; // null: gerade keine Installation
    private string? _hideInstallError;

    private HidHideStatus HideStatus => _hide?.Status ?? HidHideStatus.Unknown;

    /// <summary>HidHide fehlt → Karte mit Erklärung und "HidHide installieren".</summary>
    public bool ShowHideSetup => HasPads && (HideStatus == HidHideStatus.NotInstalled || HideInstalling);

    /// <summary>Installiert, aber erst nach einem Neustart aktiv.</summary>
    public bool ShowHideRestart => HasPads && HideStatus == HidHideStatus.RestartRequired && !HideInstalling;

    /// <summary>HidHide ist vorhanden, Verstecken klappt aber gerade nicht (belegt, Speicherort, gesperrt).</summary>
    public bool ShowHideProblem => HasPads && !HideInstalling &&
        (HideStatus == HidHideStatus.Busy || HideStatus == HidHideStatus.Ready && _hide?.ProblemKey is not null);

    /// <summary>Ohne Merkdatei kommt nur nichts Neues dazu: Was schon versteckt ist, bleibt es und lässt sich wieder zeigen.</summary>
    public string HideProblemTitle => Loc.T(_hide?.ProblemKey == HideService.JournalProblem ? "HhProblemJournalTitle" : "HhProblemTitle");

    public string HideProblemText => Loc.F(_hide?.ProblemKey ?? "HhProblemBusy", StateDrive);

    /// <summary>Laufwerk, auf dem die Merkdatei liegt ("C:").</summary>
    private static string StateDrive => Path.GetPathRoot(Log.Directory)!.TrimEnd('\\');

    public bool HideInstalling => _hidePhase is not null;
    public bool HideInstallerOpen => _hidePhase == InstallPhase.AlreadyOpen;

    public string HideInstallButtonText => Loc.T(_hidePhase switch
    {
        null => "HhInstall",
        InstallPhase.Download => "BtnDownloading",
        InstallPhase.Verify => "BtnVerifying",
        InstallPhase.Install => "BtnInstalling",
        _ => "BtnWaiting",
    });

    public string? HideInstallError => _hideInstallError;
    public bool HasHideInstallError => _hideInstallError is not null;

    public string HidHideStatusText => HideStatus switch
    {
        HidHideStatus.Ready => Loc.T("HhStatusReady"),
        HidHideStatus.NotInstalled => Loc.T("HhStatusNotInstalled"),
        HidHideStatus.RestartRequired => Loc.T("HhStatusRestart"),
        HidHideStatus.Busy => Loc.T("HhStatusBusy"),
        _ => Loc.T("HhStatusUnknown"),
    };

    public bool HidHideOk => HideStatus == HidHideStatus.Ready;

    /// <summary>Erklärung zum Verstecken nur, wenn es auch einen Schalter dafür gibt.</summary>
    public bool ShowHideFootnote => Pads.Any(p => p.ShowHideSwitch);

    private static readonly string[] HideProperties =
    [
        nameof(ShowHideSetup), nameof(ShowHideRestart), nameof(ShowHideProblem), nameof(HideProblemTitle), nameof(HideProblemText),
        nameof(HideInstalling), nameof(HideInstallerOpen), nameof(HideInstallButtonText), nameof(HideInstallError), nameof(HasHideInstallError),
        nameof(HidHideStatusText), nameof(HidHideOk), nameof(ShowHideFootnote),
    ];

    /// <summary>Neue Infos vom HideService (auf dem UI-Thread aufrufen).</summary>
    public void RefreshHide() => Update(_snapshot);

    /// <summary>Öffentlich für den Screenshot-Modus.</summary>
    public void SetHidePhase(InstallPhase? phase)
    {
        _hidePhase = phase;
        foreach (var name in HideProperties) Raise(name);
    }

    /// <summary>Gleicher abgesicherter Ablauf wie bei ViGEmBus: Download, SHA-256 + Signatur, Installation mit UAC.</summary>
    private async Task InstallHidHideAsync()
    {
        if (HideInstalling) return;
        _hideInstallError = null;
        SetHidePhase(InstallPhase.Download); // sofort: Ein zweiter Klick darf nichts mehr starten
        try
        {
            int? code = await DriverInstaller.InstallAsync(InstallerSpec.HidHide, phase => SetHidePhase(phase));
            if (code is not (null or DriverInstaller.ExitSuccess or DriverInstaller.ExitRebootRequired or DriverInstaller.ExitRebootInitiated))
                _hideInstallError = Loc.F("HhInstallFailed", code);
        }
        catch (SetupCancelledException ex) { _hideInstallError = ex.Message; }
        catch (System.Net.Http.HttpRequestException ex)
        {
            Log.Error("HidHide-Download", ex);
            _hideInstallError = Loc.T("ErrDownload");
        }
        catch (InstallerVerificationException ex)
        {
            Log.Error("HidHide-Verifikation", ex);
            _hideInstallError = ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("HidHide-Installation", ex);
            _hideInstallError = ex.Message;
        }
        finally
        {
            SetHidePhase(null);
        }

        // Der Treiber braucht nach der Installation evtl. ein paar Sekunden, bis sein Steuergerät erreichbar ist.
        for (int i = 0; i < 6 && _hide is not null; i++)
        {
            _hide.Refresh();
            await Task.Delay(1000);
            if (_hide.Status == HidHideStatus.Ready) break;
        }
    }

    // ------------------------------------------------------------------ Einstellungen

    private AppSettings S => _store.Current;

    private void Change(Action<AppSettings> mutate, params string[] alsoRaise)
    {
        _store.Update(mutate);
        foreach (var n in alsoRaise) Raise(n);
    }

    public int StickDeadzone
    {
        get => S.StickDeadzonePercent;
        set { if (S.StickDeadzonePercent != value) Change(s => s.StickDeadzonePercent = value, nameof(StickDeadzone)); }
    }

    public int TriggerDeadzone
    {
        get => S.TriggerDeadzonePercent;
        set { if (S.TriggerDeadzonePercent != value) Change(s => s.TriggerDeadzonePercent = value, nameof(TriggerDeadzone)); }
    }

    public StickMergeMode StickMode
    {
        get => S.StickMode;
        set { if (S.StickMode != value) Change(s => s.StickMode = value, nameof(StickMode)); }
    }

    public bool InvertLeftX { get => S.InvertLeftX; set => Change(s => s.InvertLeftX = value, nameof(InvertLeftX)); }
    public bool InvertLeftY { get => S.InvertLeftY; set => Change(s => s.InvertLeftY = value, nameof(InvertLeftY)); }
    public bool InvertRightX { get => S.InvertRightX; set => Change(s => s.InvertRightX = value, nameof(InvertRightX)); }
    public bool InvertRightY { get => S.InvertRightY; set => Change(s => s.InvertRightY = value, nameof(InvertRightY)); }

    public int PollingIntervalMs
    {
        get => S.PollingIntervalMs;
        set { if (S.PollingIntervalMs != value) Change(s => s.PollingIntervalMs = value, nameof(PollingIntervalMs)); }
    }

    public bool RumbleEnabled
    {
        get => S.RumbleEnabled;
        set => Change(s => s.RumbleEnabled = value, nameof(RumbleEnabled));
    }

    private bool _autostartBlocked;

    /// <summary>Im Task-Manager oder in den Windows-Einstellungen abgeschaltet: Windows übergeht den Autostart der App.</summary>
    public bool AutostartBlocked
    {
        get => _autostartBlocked;
        set
        {
            if (_autostartBlocked == value) return;
            _autostartBlocked = value;
            Raise(nameof(Autostart));
            Raise(nameof(AutostartDescription));
        }
    }

    /// <summary>Zeigt, was wirklich passiert – nicht nur, was in der App eingestellt ist. Einschalten hebt auch die Sperre auf.</summary>
    public bool Autostart
    {
        get => S.Autostart && !AutostartBlocked;
        set
        {
            if (value && AutostartBlocked)
            {
                _unblockAutostart?.Invoke();
                AutostartBlocked = false;
            }
            Change(s => s.Autostart = value, nameof(Autostart), nameof(AutostartDescription));
        }
    }

    public string AutostartDescription => Loc.T(S.Autostart && AutostartBlocked ? "GenAutostartBlocked" : "GenAutostartDesc");

    public ThemePreference Theme
    {
        get => S.Theme;
        set { if (S.Theme != value) Change(s => s.Theme = value, nameof(Theme)); }
    }

    /// <summary>Effective UI language (explicit choice or Windows display language).</summary>
    public UiLanguage Language
    {
        get => S.Language ?? Loc.SystemDefault;
        set { if (Language != value || S.Language is null) Change(s => s.Language = value, nameof(Language)); }
    }

    /// <summary>After a language switch: recompute all computed texts (pad details etc.) and refresh every binding.</summary>
    private void OnLanguageChanged()
    {
        Update(_snapshot);
        Updates.Refresh();
        Raise(string.Empty);
    }
}
