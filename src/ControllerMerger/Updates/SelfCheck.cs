using System.Diagnostics;
using System.Reflection;
using ControllerMerger.Interop;
using ControllerMerger.Services;
using ControllerMerger.Setup;
using ControllerMerger.UI;
using ControllerMerger.UI.ViewModels;

namespace ControllerMerger.Updates;

/// <summary>
/// Probestart einer neuen EXE, bevor sie die bisherige ersetzt. Zeigt, dass die Datei auf diesem PC läuft: Windows und
/// Virenscanner lassen sie zu, der Platz zum Entpacken reicht, alle Bibliotheken und Fenster lassen sich laden.
/// Der Probestart öffnet kein Fenster und ändert nichts an Einstellungen, Autostart, Controllern oder der laufenden App.
/// </summary>
internal static class SelfCheck
{
    public const string Argument = "--self-check";

    /// <summary>
    /// Bewusst nicht 0: Eine EXE, die das Argument nicht kennt, beendet sich als zweite Instanz ebenfalls mit 0.
    /// Der Wert ist Teil der Vereinbarung zwischen den Versionen und darf sich nicht ändern.
    /// </summary>
    public const int Passed = 2626;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    /// <summary>Läuft in der neuen EXE. Gibt den Rückgabewert des Prozesses zurück.</summary>
    public static int Run()
    {
        try
        {
            foreach (var name in Assembly.GetExecutingAssembly().GetReferencedAssemblies()) Assembly.Load(name);
            _ = Sdl.VersionString; // lädt SDL3.dll, ohne Geräte zu öffnen
            // Lädt die ViGEm-Bibliothek und fragt nur nach dem Treiber. Ob er installiert ist, spielt hier keine Rolle.
            if (DriverCheck.Check() is { Status: DriverStatus.Unknown } driver) throw new InvalidOperationException(driver.Detail);

            using var store = new SettingsStore(persist: false);
            var vm = new MainViewModel(store, () => { }, () => { });
            new SettingsWindow { DataContext = vm }.Close();
            new StatusPopup { DataContext = vm }.Close();
            return Passed;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    /// <summary>Startet die neue EXE zur Probe und wartet auf das Ergebnis.</summary>
    /// <exception cref="UpdateException">Die EXE startet nicht oder meldet einen Fehler.</exception>
    public static async Task TestAsync(string exe, CancellationToken ct)
    {
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo(exe, Argument)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            });
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new UpdateException("UpErrStart", "Selbsttest startet nicht", ex); }
        if (process is null) throw new UpdateException("UpErrStart", "Selbsttest startet nicht");

        using (process)
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(Timeout);
            string output;
            try
            {
                output = await process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1500); // solange die EXE noch läuft, lässt sie sich nicht löschen
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                ct.ThrowIfCancellationRequested();
                throw new UpdateException("UpErrStart", "Selbsttest: Zeitüberschreitung");
            }
            if (process.ExitCode != Passed)
                throw new UpdateException("UpErrStart", $"Selbsttest: Rückgabewert {process.ExitCode} {output.Trim()}".TrimEnd());
        }
    }
}
