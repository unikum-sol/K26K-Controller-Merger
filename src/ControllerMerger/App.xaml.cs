using System.Windows;
using System.Windows.Threading;
using ControllerMerger.Core;
using ControllerMerger.Core.Updates;
using ControllerMerger.Engine;
using ControllerMerger.HidHide;
using ControllerMerger.Interop;
using ControllerMerger.Services;
using ControllerMerger.Setup;
using ControllerMerger.UI;
using ControllerMerger.UI.ViewModels;
using ControllerMerger.Updates;
using Microsoft.Win32;

namespace ControllerMerger;

/// <summary>
/// Einstiegspunkt. Ablauf:
/// <list type="number">
/// <item>Sonder-Modi: Probestart eines Updates (--self-check), Entwicklung/Design-Council (--snapshot, --export-icon).</item>
/// <item>Einzelinstanz sicherstellen (zweiter Start öffnet die Einstellungen der laufenden Instanz).</item>
/// <item>ViGEmBus prüfen → bei Bedarf Einrichtungsassistent.</item>
/// <item>Engine starten, Tray-Symbol anzeigen. Fenster werden nur bei Bedarf erzeugt.</item>
/// </list>
/// Nach einem Update startet <see cref="OnExit"/> als letzten Schritt die neue Version.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\K26KControllerMerger.Instance";
    private const string ShowEventName = @"Local\K26KControllerMerger.ShowSettings";
    private const int ExitStartFailed = 1;

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private SettingsStore? _store;
    private InputService? _engine;
    private HideService? _hide;
    private UpdateService? _updates;
    private PendingUpdate? _pendingUpdate;
    private TrayController? _tray;
    private MainViewModel? _vm;
    private SettingsWindow? _settings;
    private SetupWindow? _setup;
    private int _openPopups;
    private DispatcherTimer? _uiTimer;
    private ThemePreference _appliedTheme;
    private bool _appliedAutostart;
    private bool _started;
    private bool _confirmUpdate;
    private bool _reopenSettings;
    private bool _sessionEnding;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ---------------------------------------------------------- Sonder-Modi
        // Der Probestart muss ganz vorn stehen: Er darf weder Einstellungen noch die laufende App berühren.
        if (e.Args.Contains(SelfCheck.Argument))
        {
            Shutdown(SelfCheck.Run());
            return;
        }
        int snap = Array.IndexOf(e.Args, "--snapshot");
        if (snap >= 0)
        {
            SnapshotRenderer.Run(e.Args.Length > snap + 1 ? e.Args[snap + 1] : "snapshots");
            Shutdown();
            return;
        }
        int icon = Array.IndexOf(e.Args, "--export-icon");
        if (icon >= 0)
        {
            File.WriteAllBytes(e.Args.Length > icon + 1 ? e.Args[icon + 1] : "AppIcon.ico", IconFactory.CreateAppIcoBytes());
            Shutdown();
            return;
        }

        // ---------------------------------------------------------- Einzelinstanz
        _mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            // Startet Windows die App ein zweites Mal (Autostart und Neustart nach der Einrichtung), bleibt es still.
            if (!e.Args.Contains(Autostart.Argument)) ShowRunningInstance();
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, -1, false);

        _confirmUpdate = e.Args.Contains(PendingUpdate.UpdatedArgument);
        DispatcherUnhandledException += OnUiError;
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log.Error("Unbehandelter Fehler", ex.ExceptionObject as Exception);
            if (ex.IsTerminating) _hide?.RestoreAll(); // versteckte Controller nicht "verlieren"
        };
        // Abmelden/Herunterfahren: OnExit läuft dann evtl. nicht mehr vollständig → hier sicher zurücksetzen.
        SessionEnding += (_, _) =>
        {
            _sessionEnding = true;
            _hide?.RestoreAll();
        };

        Log.Info($"Start {AppVersion.Display(UpdateService.InstalledVersion)} {string.Join(' ', e.Args)}".TrimEnd());
        ExtractionGuard.HoldFiles();
        _store = new SettingsStore();
        _appliedTheme = _store.Current.Theme;
        ThemeManager.Apply(_appliedTheme);
        Loc.SetLanguage(_store.Current.Language ?? Loc.SystemDefault);

        // ---------------------------------------------------------- Treiber / Ersteinrichtung
        var driver = DriverCheck.Check();
        if (!driver.IsOk)
        {
            Log.Warn($"ViGEmBus nicht verfügbar: {driver.Status} – {driver.Detail}");
            (bool ok, driver) = RunSetup(driver, firstRun: !_store.Current.SetupCompleted);
            if (!ok)
            {
                Shutdown();
                return;
            }
        }
        if (!_store.Current.SetupCompleted) _store.Update(s => s.SetupCompleted = true);

        // Autostart-Eintrag reparieren, falls die EXE verschoben wurde.
        _appliedAutostart = _store.Current.Autostart;
        if (_appliedAutostart && !Autostart.IsEnabled()) Autostart.Set(true);

        // ---------------------------------------------------------- Engine + Tray
        _engine = new InputService();
        _engine.ApplySettings(_store.Current);

        // Verstecken über HidHide: eigener Worker, bekommt Controller-Liste und Einstellungen.
        _hide = new HideService();
        _hide.UpdateSettings(_store.Current);
        _hide.Changed += () => Dispatcher.BeginInvoke(() => _vm?.RefreshHide());

        SetSuspended(Native.IsSessionDisconnected());
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _hide.Start();
        _engine.StatusChanged += s =>
        {
            _hide.UpdatePads(s);
            Dispatcher.BeginInvoke(() => OnEngineStatus(s));
        };
        _engine.Start();

        _tray = new TrayController(CreatePopup, OpenSettings, ShowUpdates);
        _updates = new UpdateService(_store, _tray.NotifyUpdate, RestartForUpdate);
        _vm = new MainViewModel(_store, OpenSettings, () => Shutdown(), RepairDriver, _hide, _updates, ShowUpdates);
        _vm.UpdateDriver(driver);
        _store.Changed += OnSettingsChanged;
        _tray.Update(_engine.Snapshot);

        if (_confirmUpdate) _updates.ReportUpdated();
        if (e.Args.Contains(PendingUpdate.FailedArgument)) _updates.ReportFailed();
        if (e.Args.Contains(PendingUpdate.ShowArgument)) ShowUpdates();
        _started = true;
    }

    private void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unbehandelter UI-Fehler", e.Exception);
        e.Handled = true;
        if (_started) return;

        // Beim Start: Ohne Tray-Symbol liefe die App unsichtbar weiter. Nach einem Update wartet die bisherige Version auf
        // das Ergebnis und stellt sich bei diesem Fehlercode wieder her – dann ohne zusätzliche Meldung.
        if (!_confirmUpdate)
            MessageBox.Show(Loc.F("StartFailed", Log.FilePath), "K26K Controller Merger", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(ExitStartFailed);
    }

    private void OnEngineStatus(EngineSnapshot snapshot)
    {
        _tray?.Update(snapshot);
        if (!_confirmUpdate || snapshot.State == EngineState.Starting) return;
        _confirmUpdate = false;
        PendingUpdate.SignalReady(); // Tray-Symbol da, Engine läuft → die bisherige Version kann sich beenden
    }

    // ------------------------------------------------------------------ Fenster

    private static void ShowRunningInstance()
    {
        try
        {
            using var show = EventWaitHandle.OpenExisting(ShowEventName);
            // Nur der gerade gestartete Prozess darf Fenster nach vorn holen; er gibt dieses Recht weiter.
            Native.AllowSetForegroundWindow(Native.AnyProcess);
            show.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException) { }
    }

    private StatusPopup CreatePopup()
    {
        var popup = new StatusPopup { DataContext = _vm };
        _vm!.Update(_engine!.Snapshot);
        _openPopups++;
        popup.Closed += (_, _) => { _openPopups--; UpdateUiTimer(); };
        UpdateUiTimer();
        return popup;
    }

    private void OpenSettings()
    {
        if (_setup is not null)
        {
            BringToFront(_setup); // zuerst die Einrichtung abschließen
            return;
        }
        if (_vm is null || _engine is null) return;
        if (_settings is null)
        {
            _settings = new SettingsWindow { DataContext = _vm };
            _settings.Closed += (_, _) => { _settings = null; UpdateUiTimer(); };
            _vm.UpdateDriver(DriverCheck.Check());
            _vm.Updates.Refresh(); // "heute" kann inzwischen gestern sein
        }
        _vm.Update(_engine.Snapshot);
        _settings.Show();
        BringToFront(_settings);
        UpdateUiTimer();
    }

    private void ShowUpdates()
    {
        OpenSettings();
        _settings?.ShowPage(SettingsWindow.Page.General);
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private (bool Completed, DriverInfo Driver) RunSetup(DriverInfo driver, bool firstRun)
    {
        var vm = new SetupViewModel(driver, firstRun);
        _setup = new SetupWindow(vm);
        try { _setup.ShowDialog(); }
        finally { _setup = null; }
        return (vm.Stage == SetupStage.Success, vm.Driver); // auch, wenn die letzte Seite mit X geschlossen wurde
    }

    /// <summary>Treiber fehlt zur Laufzeit → Assistent im Reparaturmodus. Die Engine verbindet sich danach selbst neu.</summary>
    private void RepairDriver()
    {
        if (_setup is not null)
        {
            BringToFront(_setup);
            return;
        }
        var driver = DriverCheck.Check();
        if (!driver.IsOk) (_, driver) = RunSetup(driver, firstRun: false);
        _vm?.UpdateDriver(driver);
    }

    /// <summary>UI-Aktualisierung (4 Hz) nur, solange ein Fenster offen ist – im Ruhezustand null UI-Last.</summary>
    private void UpdateUiTimer()
    {
        bool needed = _settings is not null || _openPopups > 0;
        if (needed && _uiTimer is null)
        {
            _uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
                (_, _) => _vm?.Update(_engine!.Snapshot), Dispatcher);
            _uiTimer.Start();
        }
        else if (!needed && _uiTimer is not null)
        {
            _uiTimer.Stop();
            _uiTimer = null;
        }
    }

    // ------------------------------------------------------------------ Einstellungen, Windows-Sitzung

    private void OnSettingsChanged(AppSettings s)
    {
        _engine?.ApplySettings(s);
        _hide?.UpdateSettings(s);
        Loc.SetLanguage(s.Language ?? Loc.SystemDefault); // no-op if unchanged; switches live otherwise
        if (s.Theme != _appliedTheme)
        {
            _appliedTheme = s.Theme;
            ThemeManager.Apply(s.Theme);
        }
        if (s.Autostart != _appliedAutostart)
        {
            _appliedAutostart = s.Autostart;
            Autostart.Set(s.Autostart);
        }
    }

    /// <summary>Schneller Benutzerwechsel: Controller nur in der Sitzung zusammenfassen, die gerade am Bildschirm ist.</summary>
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect:
                SetSuspended(true);
                break;
            case SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect or
                 SessionSwitchReason.SessionLogon or SessionSwitchReason.SessionUnlock:
                SetSuspended(false);
                break;
        }
    }

    private void SetSuspended(bool suspended)
    {
        _engine?.SetSuspended(suspended);
        _hide?.SetSuspended(suspended);
    }

    // ------------------------------------------------------------------ Beenden

    /// <summary>Die EXE ist ausgetauscht: App beenden, die neue Version startet am Ende von <see cref="OnExit"/>.</summary>
    private void RestartForUpdate(PendingUpdate pending)
    {
        _pendingUpdate = pending;
        _reopenSettings = _settings is not null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _updates?.Dispose();
        _tray?.Dispose();
        if (_pendingUpdate is null) _hide?.Dispose(); // versteckte Controller wieder sichtbar machen
        else _hide?.HandOver();
        _engine?.Dispose();
        _store?.Dispose();
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch (Exception) { }
            _mutex.Dispose();
        }
        if (_engine is not null) Log.Info("Beendet.");
        base.OnExit(e);

        // Erst jetzt sind Einzelinstanz-Sperre, virtueller Controller und Einstellungsdatei frei für die neue Version.
        if (_pendingUpdate is null || _sessionEnding) return;
        if (!_pendingUpdate.StartNewVersion(_reopenSettings)) _hide?.RestoreAll();
    }
}
