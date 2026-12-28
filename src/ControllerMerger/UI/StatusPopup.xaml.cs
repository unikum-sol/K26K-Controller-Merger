using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ControllerMerger.Interop;

namespace ControllerMerger.UI;

/// <summary>
/// Kompaktes Status-Popup (Rechtsklick auf das Tray-Symbol). Positioniert sich wie ein Windows-Flyout
/// am Infobereich und schließt sich, sobald es den Fokus verliert oder Esc gedrückt wird.
/// </summary>
public partial class StatusPopup : Window
{
    private bool _closing;

    /// <summary>Mausposition beim Öffnen: Danach richtet sich das Popup aus, solange es offen ist.</summary>
    private Native.Point? _anchor;

    public StatusPopup()
    {
        InitializeComponent();
        AppMark.Source = IconFactory.CreateAppImage(64);
        Deactivated += (_, _) => SafeClose();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) SafeClose(); };
        Closing += (_, _) => _closing = true;
    }

    /// <summary>Zeigt das Popup nahe der aktuellen Mausposition, vollständig innerhalb des Arbeitsbereichs.</summary>
    public void ShowNearCursor()
    {
        Opacity = 0;
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (Native.GetCursorPos(out var cursor))
        {
            _anchor = cursor;
            HwndSource.FromHwnd(hwnd)?.AddHook(KeepInPlace);
            Align(hwnd);
        }
        Opacity = 1;
        Native.SetForegroundWindow(hwnd);
        Activate();
    }

    private void Align(nint hwnd)
    {
        // Auf einem Bildschirm mit anderer Skalierung ändert das Verschieben die Größe – daher danach noch einmal ausrichten.
        for (int pass = 0; pass < 2; pass++)
        {
            UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(this);
            if (PositionFor((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY)) is not { } p) return;
            Native.SetWindowPos(hwnd, Native.HwndTopmost, p.X, p.Y, 0, 0, Native.SwpNoSize | Native.SwpNoActivate);
        }
    }

    /// <summary>
    /// Der Inhalt kann wachsen, während das Popup offen ist (neuer Controller, gefundenes Update). Damit es dabei nicht unter die
    /// Taskleiste rutscht, bekommt es mit jeder neuen Größe im selben Schritt auch die passende Position.
    /// </summary>
    private nint KeepInPlace(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != Native.WmWindowPosChanging) return 0;
        var pos = Marshal.PtrToStructure<Native.WindowPos>(lParam);
        if ((pos.Flags & Native.SwpNoSize) != 0 || PositionFor(pos.Cx, pos.Cy) is not { } p) return 0;
        pos.X = p.X;
        pos.Y = p.Y;
        pos.Flags &= ~Native.SwpNoMove;
        Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
        return 0;
    }

    /// <summary>
    /// Mittig zum Mauszeiger, aber immer im Arbeitsbereich – damit liegt das Popup bei jeder Taskleistenposition direkt an der
    /// Taskleiste. Abstand und Schatten stecken schon im Root-Margin.
    /// </summary>
    private Native.Point? PositionFor(int width, int height)
    {
        if (_anchor is not { } anchor) return null;
        var info = new Native.MonitorInfo { cbSize = Marshal.SizeOf<Native.MonitorInfo>() };
        if (!Native.GetMonitorInfo(Native.MonitorFromPoint(anchor, Native.MonitorDefaultToNearest), ref info)) return null;
        return new Native.Point
        {
            X = Fit(anchor.X, width, info.rcWork.Left, info.rcWork.Right),
            Y = Fit(anchor.Y, height, info.rcWork.Top, info.rcWork.Bottom),
        };
    }

    /// <summary>Zentriert auf <paramref name="center"/>, begrenzt auf [min, max]. Passt es nicht hinein, gewinnt der Anfang.</summary>
    private static int Fit(int center, int size, int min, int max) => Math.Max(min, Math.Min(center - size / 2, max - size));

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void OnActionClick(object sender, RoutedEventArgs e) => SafeClose();
}
