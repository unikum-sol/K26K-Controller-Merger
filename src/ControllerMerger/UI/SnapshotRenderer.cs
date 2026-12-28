using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ControllerMerger.Core;
using ControllerMerger.Engine;
using ControllerMerger.HidHide;
using ControllerMerger.Services;
using ControllerMerger.Setup;
using ControllerMerger.UI.ViewModels;
using ControllerMerger.Updates;

namespace ControllerMerger.UI;

/// <summary>
/// Entwickler-Modus <c>K26KControllerMerger.exe --snapshot &lt;ordner&gt;</c>:
/// rendert alle Oberflächen mit Beispieldaten in Hell und Dunkel als PNG (1,5-fach skaliert).
/// Grundlage für die Bewertungsrunden des Design-Councils – reproduzierbar, ohne Treiber oder Controller.
/// </summary>
internal static class SnapshotRenderer
{
    private const double Scale = 1.5;

    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        Loc.SetLanguage(UiLanguage.German); // Grundrenderings immer auf Deutsch
        Application.Current.Resources[SystemParameters.ClientAreaAnimationKey] = false; // Standbilder ohne halbe Animationen
        var store = new SettingsStore(persist: false);
        store.Update(s =>
        {
            s.DisabledDevices.Add("switch");
            s.HiddenDevices.Add(@"HID\VID_054C&PID_0CE6\DS");
        });
        var hide = new FakeHide();
        var updates = new FakeUpdates();
        var vm = new MainViewModel(store, () => { }, () => { }, () => { }, hide, updates);
        vm.UpdateDriver(new DriverInfo(DriverStatus.Ok, "1.22.0", ""));

        var pads = new List<PadSnapshot>
        {
            new("ds", 1, "DualSense", "PS5 Controller", PadKind.DualSense, ConnectionKind.Bluetooth, 80, false, true, true, -1, 0x054C, 0x0CE6),
            new("xb", 2, "Xbox Series Controller", "Xbox Series X Controller", PadKind.XboxOne, ConnectionKind.Usb, -1, false, true, true, 0, 0x045E, 0x0B12),
            new("switch", 3, "Switch Pro Controller", "Nintendo Switch Pro Controller", PadKind.SwitchPro, ConnectionKind.Bluetooth, 45, false, true, false, -1, 0x057E, 0x2009),
        };
        var running = new EngineSnapshot(EngineState.Running, 1, pads, 250, 4, "3.4.20", null, GamepadState.Neutral);
        var empty = running with { Pads = [] };
        var missing = new EngineSnapshot(EngineState.DriverMissing, -1, [], 0, 4, "3.4.20",
            "ViGEmBus wurde nicht gefunden.", GamepadState.Neutral);
        var noSlot = new EngineSnapshot(EngineState.NoFreeSlot, -1, [], 250, 4, "3.4.20", null, GamepadState.Neutral);

        foreach (bool dark in new[] { true, false })
        {
            string t = dark ? "dark" : "light";
            ThemeManager.Force(dark);
            var backdrop = new SolidColorBrush(dark ? Color.FromRgb(0x2A, 0x2F, 0x38) : Color.FromRgb(0xC9, 0xD2, 0xDE));

            hide.Status = HidHideStatus.Ready;
            vm.Update(running);
            foreach (var page in Enum.GetValues<SettingsWindow.Page>())
                RenderPage(vm, page, 680, Path.Combine(dir, $"settings-{page.ToString().ToLowerInvariant()}-{t}.png"));

            RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, $"popup-{t}.png"), backdrop);
            RenderPage(vm, SettingsWindow.Page.General, 1480, Path.Combine(dir, $"settings-general-full-{t}.png"));

            // Updates: Hinweis in Seitenleiste und Popup, Abschnitt "Updates", alle Zustände auf einem Bogen.
            updates.Available = NewVersion;
            vm.Updates.Refresh();
            RenderPage(vm, SettingsWindow.Page.Overview, 680, Path.Combine(dir, $"settings-overview-update-{t}.png"));
            RenderPage(vm, SettingsWindow.Page.General, 680, Path.Combine(dir, $"settings-update-{t}.png"));
            RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, $"popup-update-{t}.png"), backdrop);
            updates.Stage = UpdateStage.Downloading;
            vm.Updates.Refresh();
            RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, $"popup-update-loading-{t}.png"), backdrop);
            updates.Stage = UpdateStage.Idle;
            updates.Available = null;
            vm.Updates.Refresh();
            RenderUpdateStates(vm, store, Path.Combine(dir, $"update-states-{t}.png"));

            // Verstecken: HidHide fehlt bzw. braucht einen Neustart (Fenster hoch genug für die ganze Übersicht).
            hide.Status = HidHideStatus.NotInstalled;
            vm.Update(running);
            RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, $"settings-hidhide-setup-{t}.png"));
            vm.SetHidePhase(InstallPhase.AlreadyOpen);
            RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, $"settings-hidhide-installer-open-{t}.png"));
            vm.SetHidePhase(null);
            hide.Status = HidHideStatus.RestartRequired;
            vm.Update(running);
            RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, $"settings-hidhide-restart-{t}.png"));
            hide.Status = HidHideStatus.Ready;
            hide.ProblemKey = HideService.JournalProblem;
            vm.Update(running);
            RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, $"settings-hidhide-problem-{t}.png"));
            hide.ProblemKey = null;

            // Alle vier Xbox-Plätze belegt; Autostart im Task-Manager abgeschaltet.
            vm.Update(noSlot);
            RenderPage(vm, SettingsWindow.Page.Overview, 680, Path.Combine(dir, $"settings-noslot-{t}.png"));
            RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, $"popup-noslot-{t}.png"), backdrop);
            vm.Update(running);
            RenderAutostartBlocked(vm, store, Path.Combine(dir, $"settings-autostart-blocked-{t}.png"));

            vm.Update(empty);
            RenderWindow(new SettingsWindow { DataContext = vm }, 920, 680, Path.Combine(dir, $"settings-empty-{t}.png"));

            var setup = new SetupViewModel(new DriverInfo(DriverStatus.NotInstalled, null, "ViGEmBus ist nicht installiert."), firstRun: true);
            RenderWindow(new SetupWindow { DataContext = setup }, 540, 600, Path.Combine(dir, $"setup-welcome-{t}.png"));

            setup.GoTo(SetupStage.Working, activeStep: 1);
            setup.InstallSteps[0].Progress = 1;
            setup.InstallSteps[1].Progress = 0.62;
            RenderWindow(new SetupWindow { DataContext = setup }, 540, 600, Path.Combine(dir, $"setup-working-{t}.png"));

            setup.OnPhase(InstallPhase.Install);
            RenderWindow(new SetupWindow { DataContext = setup }, 540, 600, Path.Combine(dir, $"setup-installing-{t}.png"));
            setup.OnPhase(InstallPhase.AlreadyOpen);
            RenderWindow(new SetupWindow { DataContext = setup }, 540, 600, Path.Combine(dir, $"setup-installer-open-{t}.png"));

            setup.GoTo(SetupStage.Success, activeStep: 3);
            RenderWindow(new SetupWindow { DataContext = setup }, 540, 600, Path.Combine(dir, $"setup-success-{t}.png"));

            var repair = new SetupViewModel(new DriverInfo(DriverStatus.AccessFailed, "1.22.0",
                "ViGEmBus ist installiert, aber nicht aktiv. Meist hilft ein Neustart von Windows."), firstRun: false);
            RenderWindow(new SetupWindow { DataContext = repair }, 540, 600, Path.Combine(dir, $"setup-repair-{t}.png"));

            vm.Update(missing);
            vm.UpdateDriver(new DriverInfo(DriverStatus.NotInstalled, null, ""));
            RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, $"popup-error-{t}.png"), backdrop);
            if (dark)
            {
                var w = new SettingsWindow { DataContext = vm };
                RenderWindow(w, 920, 680, Path.Combine(dir, $"settings-error-{t}.png"));
            }
            vm.UpdateDriver(new DriverInfo(DriverStatus.Ok, "1.22.0", ""));
        }

        // Englische Varianten (Layout-Prüfung der zweiten Sprache)
        vm.Language = UiLanguage.English;
        Loc.SetLanguage(UiLanguage.English);
        ThemeManager.Force(dark: true);
        vm.Update(running);
        foreach (var page in Enum.GetValues<SettingsWindow.Page>())
            RenderPage(vm, page, 680, Path.Combine(dir, $"en-settings-{page.ToString().ToLowerInvariant()}-dark.png"));
        RenderUpdateStates(vm, store, Path.Combine(dir, "en-update-states-dark.png"));
        RenderAutostartBlocked(vm, store, Path.Combine(dir, "en-settings-autostart-blocked-dark.png"));
        vm.Update(noSlot);
        RenderPage(vm, SettingsWindow.Page.Overview, 680, Path.Combine(dir, "en-settings-noslot-dark.png"));
        var enBackdrop = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x38));
        RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, "en-popup-noslot-dark.png"), enBackdrop);
        hide.Status = HidHideStatus.NotInstalled;
        vm.Update(running);
        RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, "en-settings-hidhide-setup-dark.png"));
        vm.SetHidePhase(InstallPhase.AlreadyOpen);
        RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, "en-settings-hidhide-installer-open-dark.png"));
        vm.SetHidePhase(null);
        hide.Status = HidHideStatus.Ready;
        hide.ProblemKey = HideService.JournalProblem;
        vm.Update(running);
        RenderWindow(new SettingsWindow { DataContext = vm }, 920, 860, Path.Combine(dir, "en-settings-hidhide-problem-dark.png"));
        hide.ProblemKey = null;
        vm.Update(running);
        RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, "en-popup-dark.png"), enBackdrop);
        updates.Available = NewVersion;
        vm.Updates.Refresh();
        RenderWindow(new StatusPopup { DataContext = vm }, 384, null, Path.Combine(dir, "en-popup-update-dark.png"), enBackdrop);
        RenderPage(vm, SettingsWindow.Page.General, 680, Path.Combine(dir, "en-settings-update-dark.png"));
        updates.Available = null;
        vm.Updates.Refresh();
        var enSetup = new SetupViewModel(new DriverInfo(DriverStatus.NotInstalled, null, ""), firstRun: true);
        RenderWindow(new SetupWindow { DataContext = enSetup }, 540, 600, Path.Combine(dir, "en-setup-welcome-dark.png"));
        enSetup.GoTo(SetupStage.Working);
        enSetup.OnPhase(InstallPhase.Install);
        RenderWindow(new SetupWindow { DataContext = enSetup }, 540, 600, Path.Combine(dir, "en-setup-installing-dark.png"));
        enSetup.OnPhase(InstallPhase.AlreadyOpen);
        RenderWindow(new SetupWindow { DataContext = enSetup }, 540, 600, Path.Combine(dir, "en-setup-installer-open-dark.png"));
        RenderWindow(new SetupWindow { DataContext = new SetupViewModel(new DriverInfo(DriverStatus.AccessFailed, "1.22.0", ""), firstRun: false) },
            540, 600, Path.Combine(dir, "en-setup-repair-dark.png"));
        Loc.SetLanguage(UiLanguage.German);

        foreach (var state in Enum.GetValues<TrayState>())
            foreach (bool light in new[] { false, true })
                SaveTrayPreview(state, light, Path.Combine(dir, $"tray-{state.ToString().ToLowerInvariant()}-{(light ? "light" : "dark")}.png"));

        Log.Info($"Snapshots geschrieben nach {Path.GetFullPath(dir)}");
    }

    /// <summary>Beispiel-Zustand fürs Verstecken: DualSense ist versteckt, der Switch-Controller nicht zuordenbar.</summary>
    private sealed class FakeHide : IHideSource
    {
        public HidHideStatus Status { get; set; } = HidHideStatus.Ready;
        public string? ProblemKey { get; set; }
        public PadHideInfo? Get(uint padId) => padId switch
        {
            1 => new(@"HID\VID_054C&PID_0CE6\DS", Status == HidHideStatus.Ready), // schon versteckt
            2 => new(@"USB\VID_045E&PID_0B12\XB", Status == HidHideStatus.Ready && ProblemKey is null),
            _ => new(null, false),
        };
        public event Action? Changed { add { } remove { } }
        public void Refresh() { }
    }

    private static readonly Version NewVersion = new(1, 5);

    /// <summary>Beispiel-Zustand der Update-Funktion.</summary>
    private sealed class FakeUpdates : IUpdateSource
    {
        public UpdateStage Stage { get; set; }
        public double Progress { get; init; } = 0.47;
        public Version Current { get; init; } = UpdateService.InstalledVersion;
        public Version? Available { get; set; }
        public long Size => 74L * 1024 * 1024;
        public bool CanInstall { get; init; } = true;
        public string? ErrorKey { get; init; }
        public bool InstallFailed => ErrorKey is not null && Available is not null;
        public bool JustUpdated { get; init; }
        public DateTimeOffset? LastCheck { get; init; } = new(DateTime.Today.AddHours(16.1));
        public event Action? Changed { add { } remove { } }
        public Task CheckAsync() => Task.CompletedTask;
        public Task InstallAsync() => Task.CompletedTask;
        public void Cancel() { }
    }

    /// <summary>Die Karte "Updates" in allen Zuständen, so breit wie im Fenster.</summary>
    private static void RenderUpdateStates(MainViewModel vm, SettingsStore store, string path)
    {
        var states = new FakeUpdates[]
        {
            new(),
            new() { LastCheck = null },
            new() { Stage = UpdateStage.Checking },
            new() { Available = NewVersion },
            new() { Available = NewVersion, Stage = UpdateStage.Downloading },
            new() { Available = NewVersion, Stage = UpdateStage.Verifying },
            new() { Available = NewVersion, Stage = UpdateStage.Waiting },
            new() { Available = NewVersion, Stage = UpdateStage.Restarting },
            new() { Current = NewVersion, JustUpdated = true },
            new() { ErrorKey = "UpErrOffline" },
            new() { Available = NewVersion, ErrorKey = "UpErrStart" },
            new() { Available = NewVersion, CanInstall = false },
        };
        const double cardWidth = 582;
        var columns = new[] { new StackPanel { Width = cardWidth }, new StackPanel { Width = cardWidth, Margin = new Thickness(24, 0, 0, 0) } };
        for (int i = 0; i < states.Length; i++)
        {
            var window = new SettingsWindow { DataContext = vm };
            var card = (Border)window.FindName("UpdateCard");
            ((Panel)card.Parent).Children.Remove(card);
            card.DataContext = new UpdateViewModel(store, states[i], () => { });
            card.Margin = new Thickness(0, 12, 0, 12);
            columns[i * 2 / states.Length].Children.Add(card);
            window.Close();
        }
        var sheet = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 12, 24, 12) };
        foreach (var column in columns) sheet.Children.Add(column);
        RenderWindow(new Window { Content = sheet }, 2 * cardWidth + 3 * 24, null, path);
    }

    private static void RenderAutostartBlocked(MainViewModel vm, SettingsStore store, string path)
    {
        store.Update(s => s.Autostart = true);
        vm.AutostartBlocked = true;
        RenderPage(vm, SettingsWindow.Page.General, 1480, path);
        vm.AutostartBlocked = false;
        store.Update(s => s.Autostart = false);
    }

    private static void RenderPage(MainViewModel vm, SettingsWindow.Page page, double height, string path)
    {
        var window = new SettingsWindow { DataContext = vm };
        window.ShowPage(page);
        RenderWindow(window, 920, height, path);
    }

    /// <summary>Löst den Inhalt aus dem (nie angezeigten) Fenster, layoutet ihn und rendert ihn als PNG.</summary>
    private static void RenderWindow(Window window, double width, double? height, string path, Brush? backdrop = null)
    {
        if (window is SetupWindow sw) sw.UpdateHero();
        var content = (FrameworkElement)window.Content;
        window.Content = null;

        var host = new Border
        {
            Background = backdrop ?? (Brush)Application.Current.FindResource("Brush.Window"),
            Child = content,
            Width = width,
            DataContext = window.DataContext,
            UseLayoutRounding = true,
        };
        if (backdrop is not null) host.Padding = new Thickness(24);
        if (backdrop is not null) host.Width = width + 48;
        foreach (var key in window.Resources.Keys) host.Resources[key] = window.Resources[key];
        if (NameScope.GetNameScope(window) is { } names) NameScope.SetNameScope(host, names); // Bindungen über ElementName
        TextOptions.SetTextFormattingMode(host, TextFormattingMode.Ideal);
        if (height is { } h) host.Height = h;

        host.Measure(new Size(host.Width, height ?? double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();

        int pw = (int)Math.Ceiling(host.ActualWidth * Scale), ph = (int)Math.Ceiling(host.ActualHeight * Scale);
        var bmp = new RenderTargetBitmap(pw, ph, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(host);
        Save(bmp, path);
        window.Close();
    }

    private static void SaveTrayPreview(TrayState state, bool lightTaskbar, string path)
    {
        // Simulierte Taskleiste mit dem Symbol in 16/24/32 px.
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Background = new SolidColorBrush(lightTaskbar ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x20, 0x20, 0x20)),
        };
        foreach (int size in new[] { 16, 24, 32 })
        {
            using var icon = IconFactory.CreateTrayIcon(state, lightTaskbar, size);
            using var bitmap = icon.ToBitmap();
            using var ms = new MemoryStream();
            bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            ms.Position = 0;
            var img = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bar.Children.Add(new Image { Source = img, Width = size, Height = size, Margin = new Thickness(12) });
        }
        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bar.Arrange(new Rect(bar.DesiredSize));
        var bmp = new RenderTargetBitmap((int)bar.ActualWidth * 2, (int)bar.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(bar);
        Save(bmp, path);
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
