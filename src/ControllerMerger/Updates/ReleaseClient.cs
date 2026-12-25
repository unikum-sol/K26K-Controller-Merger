using System.Net;
using System.Net.Http;
using ControllerMerger.Core.Updates;
using ControllerMerger.Services;

namespace ControllerMerger.Updates;

/// <summary>
/// Fragt GitHub nach dem neuesten Release. Ohne Anmeldung und ohne Angaben zum PC oder zur installierten Version;
/// GitHub sieht wie bei jedem Seitenaufruf die IP-Adresse.
/// </summary>
internal static class ReleaseClient
{
    public const string UserAgent = "K26KControllerMerger-Update/1.0";
    private const int MaxResponseBytes = 2 * 1024 * 1024;

    /// <exception cref="UpdateException">
    /// GitHub ist nicht erreichbar, antwortet unerwartet oder das neueste Release enthält keine installierbare EXE.
    /// </exception>
    public static async Task<AppRelease> GetLatestAsync(CancellationToken ct)
    {
        try
        {
            using var http = Downloader.CreateClient(UserAgent);
            http.MaxResponseContentBufferSize = MaxResponseBytes;
            using var request = new HttpRequestMessage(HttpMethod.Get, UpdateSource.LatestRelease);
            // Bewusst ohne feste API-Version: Läuft sie bei GitHub aus, bekämen alle installierten Apps nur noch Fehler.
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            // Eigener Thread: Vor der ersten Anfrage sucht Windows den Proxy, das kann Sekunden dauern.
            using var response = await Task.Run(() => http.SendAsync(request, ct), ct);
            // Ohne Anmeldung sind 60 Anfragen pro Stunde und IP-Adresse frei – in großen Netzen teilen sich die viele PCs.
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("UpErrLimit", $"GitHub: HTTP {(int)response.StatusCode}");
            response.EnsureSuccessStatusCode();
            return ReleaseFeed.Parse(await response.Content.ReadAsStringAsync(ct)) ??
                   throw new UpdateException("UpErrAnswer", "Das neueste Release enthält keine installierbare EXE.");
        }
        catch (HttpRequestException ex)
        {
            // Mit Statuscode hat GitHub geantwortet, nur nicht wie erwartet (z. B. 404 oder 500).
            throw new UpdateException(ex.StatusCode is null ? "UpErrOffline" : "UpErrAnswer", "GitHub-Abfrage", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("UpErrOffline", "GitHub antwortet nicht", ex);
        }
        catch (FormatException ex) { throw new UpdateException("UpErrAnswer", "GitHub-Abfrage", ex); }
    }
}

/// <summary>Adressen für die Update-Suche. Nur Testbauten (-p:UpdateTestServer=…) dürfen einen lokalen Server nennen.</summary>
internal static class UpdateSource
{
#if UPDATE_TEST_SERVER
    private static readonly Uri TestServer = new(System.Reflection.CustomAttributeExtensions
        .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(UpdateSource).Assembly)
        .First(a => a.Key == "UpdateTestServer").Value!);

    public static Uri LatestRelease => new(TestServer, "latest.json");
    public static Uri Download(AppRelease release) => new(TestServer, $"{release.Tag}/{ReleaseFeed.AssetName}");
#else
    public static Uri LatestRelease => ReleaseFeed.LatestApi;
    public static Uri Download(AppRelease release) => release.DownloadUri;
#endif
}
