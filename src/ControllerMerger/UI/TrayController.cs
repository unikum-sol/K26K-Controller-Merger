using ControllerMerger.Core.Updates;
using ControllerMerger.Engine;
using Hardcodet.Wpf.TaskbarNotification;

namespace ControllerMerger.UI;

/// <summary>
/// Tray-Symbol: Rechtsklick → Status-Popup, Doppelklick → Einstellungen.
/// Symbol und Tooltip spiegeln den Engine-Status (aktiv / kein Controller / Problem).
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly Func<StatusPopup> _createPopup;
    private readonly Action _openSettings;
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
        _icon = new TaskbarIcon { NoLeftClickDelay = true, ToolTipText = "K26K Controller Merger" };
        _icon.TrayRightMouseUp += (_, _) => ShowPopup();
        _icon.TrayMouseDoubleClick += (_, _) => { ClosePopup(); _openSettings(); };
        _icon.TrayBalloonTipClicked += (_, _) => { ClosePopup(); showUpdates(); };
        ThemeManager.Changed += () => Update(_lastSnapshot, force: true);
        Loc.Changed += () => Update(_lastSnapshot);
    }

    private EngineSnapshot _lastSnapshot = EngineSnapshot.Initial;

    public void Update(EngineSnapshot snap, bool force = false)
    {
        _lastSnapshot = snap;
        var state = snap.State switch
        {
            EngineState.Running when snap.VirtualSlot >= 0 && snap.ActivePadCount > 0 => TrayState.Active,
            EngineState.Running or EngineState.Starting => TrayState.Idle,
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
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}
