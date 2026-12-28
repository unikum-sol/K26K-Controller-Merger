using System.Windows.Threading;
using ControllerMerger.Core.Updates;
using ControllerMerger.Engine;
using ControllerMerger.Services;
using Hardcodet.Wpf.TaskbarNotification;

namespace ControllerMerger.UI;

/// <summary>
/// Tray-Symbol: Rechtsklick → Status-Popup, Doppelklick → Einstellungen.
/// Symbol und Tooltip spiegeln den Engine-Status (aktiv / kein Controller / Problem).
/// </summary>
internal sealed class TrayController : IDisposable
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(2), SlowestRetry = TimeSpan.FromMinutes(1);

    private TaskbarIcon _icon;
    private DispatcherTimer? _retry;
    private readonly Func<StatusPopup> _createPopup;
    private readonly Action _openSettings;
    private readonly Action _showUpdates;
    private StatusPopup? _popup;
    private TrayState? _state;
    private bool? _lightTaskbar;
    private int _iconSize;
    private System.Drawing.Icon? _currentIcon;
    private long _popupClosedAt;

    public TrayController(Func<StatusPopup> createPopup, Action openSettings, Action showUpdates)
    {
        _createPopup = createPopup;
        _openSettings = openSettings;
        _showUpdates = showUpdates;
        _icon = CreateIcon();
        if (!_icon.IsTaskbarIconCreated) RetryUntilVisible();
        ThemeManager.Changed += () => Update(_lastSnapshot, force: true);
        Loc.Changed += () => Update(_lastSnapshot);
    }

    private TaskbarIcon CreateIcon()
    {
        var icon = new TaskbarIcon { NoLeftClickDelay = true, ToolTipText = "K26K Controller Merger" };
        icon.TrayRightMouseUp += (_, _) => ShowPopup();
        icon.TrayMouseDoubleClick += (_, _) => { ClosePopup(); _openSettings(); };
        icon.TrayBalloonTipClicked += (_, _) => { ClosePopup(); _showUpdates(); };
        return icon;
    }

    /// <summary>
    /// Kurz nach der Anmeldung ist der Explorer manchmal so beschäftigt, dass er das Symbol ablehnt. Die Bibliothek belässt es
    /// dabei, und die App liefe unsichtbar. Jeder neue Versuch benutzt ein neues Symbol: Hat Windows das alte trotz der Absage
    /// angelegt, würde es ein zweites mit derselben Kennung immer wieder ablehnen.
    /// </summary>
    private void RetryUntilVisible()
    {
        Log.Warn("Tray-Symbol wurde von Windows noch nicht angenommen – neuer Versuch folgt.");
        _retry = new DispatcherTimer { Interval = FirstRetry };
        _retry.Tick += (_, _) =>
        {
            if (!_icon.IsTaskbarIconCreated) // kann inzwischen da sein: Die Bibliothek reagiert auf einen neu gestarteten Explorer
            {
                _icon.Dispose();
                _icon = CreateIcon();
                Update(_lastSnapshot, force: true);
            }
            if (_icon.IsTaskbarIconCreated)
            {
                Log.Info("Tray-Symbol angelegt.");
                _retry.Stop();
            }
            else _retry.Interval = _retry.Interval * 2 < SlowestRetry ? _retry.Interval * 2 : SlowestRetry;
        };
        _retry.Start();
    }

    private EngineSnapshot _lastSnapshot = EngineSnapshot.Initial;

    public void Update(EngineSnapshot snap, bool force = false)
    {
        _lastSnapshot = snap;
        var state = snap.State switch
        {
            EngineState.Running when snap.VirtualSlot >= 0 && snap.ActivePadCount > 0 => TrayState.Active,
            EngineState.Running or EngineState.Starting => TrayState.Idle,
            EngineState.NoFreeSlot => TrayState.Warning,
            _ => TrayState.Problem,
        };
        bool light = ThemeManager.TaskbarIsLight();
        int size = Interop.Native.TrayIconSize();
        if (force || state != _state || light != _lightTaskbar || size != _iconSize)
        {
            _state = state;
            _lightTaskbar = light;
            _iconSize = size;
            var old = _currentIcon;
            _currentIcon = IconFactory.CreateTrayIcon(state, light, size);
            _icon.Icon = _currentIcon;
            old?.Dispose();
        }

        _icon.ToolTipText = snap.State switch
        {
            EngineState.Running => snap.Pads.Count switch
            {
                0 => Loc.T("TrayNone"),
                _ when snap.ActivePadCount == 0 => Loc.T("TrayPaused"),
                1 => Loc.T("TrayOne"),
                var n => Loc.F("TraySome", snap.ActivePadCount, n),
            },
            EngineState.DriverMissing => Loc.T("TrayDriver"),
            EngineState.NoFreeSlot => Loc.T("TraySlot"),
            EngineState.Error => Loc.T("TrayError"),
            _ => Loc.T("TrayStarting"),
        };
    }

    /// <summary>Windows-Meldung zu einer neuen Version. Ein Klick darauf öffnet die Einstellungen bei "Updates".</summary>
    /// <returns>false, wenn sie gerade stören würde (z. B. Vollbild-Spiel) – dann später noch einmal versuchen.</returns>
    public bool NotifyUpdate(Version version)
    {
        if (!Interop.Native.AcceptsNotifications()) return false;
        _icon.ShowBalloonTip(Loc.F("UpAvailable", AppVersion.Display(version)), Loc.T("UpNotifyText"), BalloonIcon.Info);
        return true;
    }

    private void ShowPopup()
    {
        if (_popup is not null) { ClosePopup(); return; }
        // Rechtsklick bei offenem Popup: Das Drücken hat es schon geschlossen (Fokusverlust), das Loslassen soll es
        // nicht gleich wieder öffnen.
        if (Environment.TickCount64 - _popupClosedAt < 250) return;
        _popup = _createPopup();
        _popup.Closed += (_, _) =>
        {
            _popup = null;
            _popupClosedAt = Environment.TickCount64;
        };
        _popup.ShowNearCursor();
    }

    private void ClosePopup()
    {
        _popup?.Close();
        _popup = null;
    }

    public void Dispose()
    {
        ClosePopup();
        _retry?.Stop();
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}
