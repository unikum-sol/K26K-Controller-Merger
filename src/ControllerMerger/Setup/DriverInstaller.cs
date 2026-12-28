using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControllerMerger.Interop;
using ControllerMerger.Services;

namespace ControllerMerger.Setup;

public sealed class InstallerVerificationException(string message) : Exception(message);

/// <summary>Bewusster Abbruch mit nutzerfreundlicher Meldung (UAC abgelehnt, Installer abgebrochen).</summary>
public sealed class SetupCancelledException(string message) : OperationCanceledException(message);

/// <summary>Eine fest gepinnte Treiber-Installationsdatei (Version, Download-Adresse, SHA-256).</summary>
internal sealed record InstallerSpec(string Name, string Version, string Sha256, string FileName, Uri DownloadUri)
{
    public static readonly InstallerSpec ViGEmBus = new("ViGEmBus", "1.22.0",
        "89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a",
        "ViGEmBus_1.22.0_x64_x86_arm64.exe",
        new("https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe"));

    /// <summary>HidHide 1.5.230 – neueste Version mit offiziellem GitHub-Release.</summary>
    public static readonly InstallerSpec HidHide = new("HidHide", "1.5.230",
        "f4bbbcb82e6258641b887c74bc81c4c5f66e4aa811808dfc304347687b7605f6",
        "HidHide_1.5.230_x64.exe",
        new("https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe"));
}

internal enum InstallPhase
{
    Download,
    Verify,
    Install,

    /// <summary>Der Installer von vorhin ist noch offen: Es wird auf ihn gewartet, ein zweiter startet nicht.</summary>
    AlreadyOpen,
}

/// <summary>
/// Lädt einen Treiber-Installer (ViGEmBus oder HidHide), verifiziert ihn und startet ihn mit Administratorrechten.
/// Sicherheitskonzept (Architektur-Council, einstimmig):
/// <list type="bullet">
/// <item>Version FEST gepinnt – niemals "latest".</item>
/// <item>SHA-256 der exakten Datei gepinnt.</item>
/// <item>Zusätzlich gültige Authenticode-Signatur mit erwartetem Herausgeber.</item>
/// <item>Download in ein frisches, eigenes Temp-Verzeichnis; Start erst nach erfolgreicher Prüfung.</item>
/// </list>
/// </summary>
internal static class DriverInstaller
{
    public const string ExpectedSigner = "CN=Nefarius Software Solutions e.U.";

    /// <summary>Installer-Rückgabewerte (MSI/Burn-Konvention).</summary>
    public const int ExitSuccess = 0;
    public const int ExitRebootRequired = 3010;
    public const int ExitRebootInitiated = 1641;
    public const int ExitUserCancel = 1602;

    private const long MaxInstallerBytes = 64 * 1024 * 1024;
    private const string FolderPrefix = "K26KControllerMerger-Setup-";

    /// <summary>
    /// Der ganze Ablauf: laden, prüfen, installieren. Laden und Prüfen lassen sich abbrechen. Der Installer nur in seinem eigenen
    /// Fenster: Er läuft mit Administratorrechten, die App könnte allenfalls aufhören, auf ihn zu warten.
    /// </summary>
    /// <returns>
    /// Exit-Code des Installers. null, wenn er schon offen war (<see cref="InstallPhase.AlreadyOpen"/>): Ob es geklappt hat, zeigt
    /// dann nur der Zustand des Treibers.
    /// </returns>
    /// <exception cref="SetupCancelledException">Die UAC-Abfrage oder die Installation wurde abgelehnt.</exception>
    /// <exception cref="InstallerVerificationException">Die geladene Datei ist nicht das Original.</exception>
    public static async Task<int?> InstallAsync(InstallerSpec spec, Action<InstallPhase> onPhase, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        bool open = IsRunning(spec);
        string? file = null;
        try
        {
            if (!open)
            {
                onPhase(InstallPhase.Download);
                file = await DownloadAsync(spec, progress, ct);
                onPhase(InstallPhase.Verify);
                await Task.Run(() => Verify(spec, file), ct);
                ct.ThrowIfCancellationRequested(); // ab hier nicht mehr abzubrechen
            }
            onPhase(open ? InstallPhase.AlreadyOpen : InstallPhase.Install);

            // Der Installer bietet selbst an, Windows neu zu starten. Dann ist für die App keine Zeit mehr, ihren Start danach
            // vorzumerken – also schon jetzt.
            Autostart.ResumeAfterReboot(provisional: true);
            try
            {
                int? code = open ? await WaitUntilClosedAsync(spec) : await RunElevatedAsync(spec, file!);
                if (code == ExitUserCancel) throw new SetupCancelledException(UI.Loc.T("ErrInstallerCancelled"));
                if (code is ExitRebootRequired or ExitRebootInitiated) Autostart.ResumeAfterReboot();
                return code;
            }
            finally
            {
                Autostart.CancelProvisionalResume();
            }
        }
        finally
        {
            if (file is not null) DeleteFolder(Path.GetDirectoryName(file)!);
        }
    }

    public static bool IsRunning(InstallerSpec spec)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(spec.FileName));
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    private static async Task<int?> WaitUntilClosedAsync(InstallerSpec spec)
    {
        Log.Info($"{spec.Name}-Installer ist noch offen – die App wartet auf ihn.");
        while (IsRunning(spec)) await Task.Delay(1000);
        return null;
    }

    private static async Task<string> DownloadAsync(InstallerSpec spec, IProgress<double>? progress, CancellationToken ct)
    {
        RemoveLeftovers();
        string dir = Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, spec.FileName);
        try
        {
            using var http = Downloader.CreateClient("K26KControllerMerger-Setup/1.0");
            long bytes = await Downloader.ToFileAsync(http, spec.DownloadUri, file, MaxInstallerBytes, progress, ct);
            Log.Info($"{spec.Name}-Installer geladen: {bytes} Bytes");
            return file;
        }
        catch (Exception)
        {
            DeleteFolder(dir); // der Aufrufer kennt den Ordner bei einem Fehler nicht
            throw;
        }
    }

    /// <summary>Wirft <see cref="InstallerVerificationException"/>, wenn Hash oder Signatur nicht stimmen.</summary>
    private static void Verify(InstallerSpec spec, string path)
    {
        using (var stream = File.OpenRead(path)) VerifyHash(spec, stream);

        if (!Native.HasValidAuthenticodeSignature(path))
            throw new InstallerVerificationException(UI.Loc.T("ErrSignature"));

#pragma warning disable SYSLIB0057 // nur Lesen des Signaturzertifikats einer bereits geprüften Datei
        using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        if (!cert.Subject.StartsWith(ExpectedSigner, StringComparison.OrdinalIgnoreCase))
            throw new InstallerVerificationException(UI.Loc.F("ErrPublisher", cert.Subject));

        Log.Info($"{spec.Name}-Installer verifiziert (SHA-256 + Authenticode).");
    }

    private static void VerifyHash(InstallerSpec spec, Stream stream)
    {
        string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (!string.Equals(actual, spec.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InstallerVerificationException(UI.Loc.T("ErrHash"));
    }

    /// <summary>Startet den Installer über UAC und wartet auf das Ende.</summary>
    private static async Task<int> RunElevatedAsync(InstallerSpec spec, string path)
    {
        Process? process;
        // Der Installer läuft mit Administratorrechten: Die Datei bleibt gesperrt, während ihre Prüfsumme noch einmal
        // geprüft und sie gestartet wird – so kann sie niemand zwischen Prüfung und Start austauschen.
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            VerifyHash(spec, locked);
            try
            {
                process = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(path)!,
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
            {
                throw new SetupCancelledException(UI.Loc.T("ErrUacDenied"));
            }
        }

        if (process is null) throw new InvalidOperationException("Installer konnte nicht gestartet werden.");
        using (process)
        {
            await process.WaitForExitAsync();
            Log.Info($"{spec.Name}-Installer beendet mit Code {process.ExitCode}");
            return process.ExitCode;
        }
    }

    /// <summary>
    /// Entfernt Ordner, die liegen blieben, weil die App während einer Installation beendet wurde. Neue bleiben unberührt: Sie
    /// könnten zu einer Installation gehören, die gerade läuft.
    /// </summary>
    public static void RemoveLeftovers()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), FolderPrefix + "*"))
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) > TimeSpan.FromHours(1)) DeleteFolder(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nicht kritisch */ }
    }

    private static void DeleteFolder(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Temp-Verzeichnis – nicht kritisch */ }
    }
}
