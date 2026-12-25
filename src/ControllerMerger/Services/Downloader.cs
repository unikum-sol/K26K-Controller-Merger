using System.Net.Http;

namespace ControllerMerger.Services;

/// <summary>
/// Lädt eine Datei per HTTPS. Netzwerkprobleme kommen immer als <see cref="HttpRequestException"/> an – auch
/// Zeitüberschreitungen und abgerissene Verbindungen, die .NET sonst als "abgebrochen" bzw. als E/A-Fehler meldet.
/// </summary>
internal static class Downloader
{
    /// <summary>So lange darf die Gegenseite höchstens schweigen. Langsame, aber laufende Downloads brechen nicht ab.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    public static HttpClient CreateClient(string userAgent)
    {
        var http = new HttpClient { Timeout = StallTimeout }; // gilt nur bis zu den Antwort-Kopfzeilen
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return http;
    }

    /// <param name="maxBytes">Obergrenze; eine größere Antwort bricht den Download ab.</param>
    /// <returns>Anzahl der geladenen Bytes.</returns>
    /// <exception cref="HttpRequestException">Netzwerkfehler, Zeitüberschreitung oder zu große Antwort.</exception>
    /// <exception cref="OperationCanceledException">Nur, wenn <paramref name="ct"/> abgebrochen wurde.</exception>
    public static async Task<long> ToFileAsync(HttpClient http, Uri uri, string file, long maxBytes,
        IProgress<double>? progress, CancellationToken ct)
    {
        // Eigener Thread: Vor der ersten Anfrage sucht Windows den Proxy, das kann Sekunden dauern.
        using var response = await Network(() => Task.Run(() =>
            http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct), ct), ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? -1;
        if (total > maxBytes) throw new HttpRequestException($"Antwort zu groß: {total} Bytes.");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = File.Create(file);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[81920];
        long read = 0;
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            int n = await Network(() => source.ReadAsync(buffer, stall.Token).AsTask(), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
            if (read > maxBytes) throw new HttpRequestException($"Antwort größer als {maxBytes} Bytes.");
            await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            if (total > 0) progress?.Report((double)read / total);
        }
        if (total >= 0 && read != total) throw new HttpRequestException($"Unvollständig: {read} von {total} Bytes.");
        target.Flush(flushToDisk: true); // sonst könnte nach einem Stromausfall eine leere Datei zurückbleiben
        progress?.Report(1);
        return read;
    }

    private static async Task<T> Network<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { return await action().ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("Zeitüberschreitung.", ex);
        }
        catch (IOException ex) { throw new HttpRequestException("Verbindung abgerissen.", ex); }
    }
}
