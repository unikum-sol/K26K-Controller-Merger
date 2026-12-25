using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ControllerMerger.Interop;

namespace ControllerMerger.UI;

/// <summary>
/// Kompaktes Status-Popup (Rechtsklick auf das Tray-Symbol). Positioniert sich wie ein Windows-Flyout
/// am Infobereich und schließt sich, sobald es den Fokus verliert oder Esc gedrückt wird.
/// </summary>
public partial class StatusPopup : Window
{
    private bool _closing;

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
        MoveToCursor(hwnd);
        Opacity = 1;
        Native.SetForegroundWindow(hwnd);
        Activate();
    }

    private void MoveToCursor(nint hwnd)
    {
        if (!Native.GetCursorPos(out var cursor)) return;
        var info = new Native.MonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MonitorInfo>() };
        if (!Native.GetMonitorInfo(Native.MonitorFromPoint(cursor, Native.MonitorDefaultToNearest), ref info)) return;

        // Auf einem Bildschirm mit anderer Skalierung ändert das Verschieben die Größe – daher danach noch einmal ausrichten.
        for (int pass = 0; pass < 2; pass++)
        {
            UpdateLayout();
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            // Abstand und Schatten stecken schon im Root-Margin. Mittig zum Mauszeiger, aber immer im Arbeitsbereich –
            // damit liegt das Popup bei jeder Taskleistenposition direkt an der Taskleiste.
            int x = Fit(cursor.X, w, info.rcWork.Left, info.rcWork.Right);
            int y = Fit(cursor.Y, h, info.rcWork.Top, info.rcWork.Bottom);
            Native.SetWindowPos(hwnd, Native.HwndTopmost, x, y, 0, 0, Native.SwpNoSize | Native.SwpNoActivate);
        }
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
