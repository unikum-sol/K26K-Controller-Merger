using System.Text.Json;
using System.Text.RegularExpressions;

namespace ControllerMerger.Core.Updates;

/// <summary>Ein veröffentlichtes Release, das sich installieren lässt.</summary>
public sealed record AppRelease(Version Version, string Tag, long Size, string Sha256)
{
    /// <summary>Adresse der EXE. Aus festen Bestandteilen und dem geprüften Tag gebaut, nicht aus der Antwort übernommen.</summary>
    public Uri DownloadUri => new($"{ReleaseFeed.RepositoryUrl}/releases/download/{Tag}/{ReleaseFeed.AssetName}");
}

/// <summary>
/// Liest die Antwort von GitHub auf die Frage nach dem neuesten Release. Repository, Dateiname und Adressen stehen fest
/// im Programm: Eine Antwort kann nur Version, Größe und Prüfsumme liefern, aber nie eine andere Quelle vorgeben.
/// </summary>
public static partial class ReleaseFeed
{
    public const string Repository = "unikum-sol/K26K-Controller-Merger";
    public const string RepositoryUrl = "https://github.com/" + Repository;
    public const string AssetName = "K26KControllerMerger.exe";

    /// <summary>Obergrenze für die EXE (derzeit rund 77 MB) – schützt vor endlosen Antworten.</summary>
    public const long MaxAssetBytes = 300L * 1024 * 1024;

    public static readonly Uri LatestApi = new($"https://api.github.com/repos/{Repository}/releases/latest");
    public static readonly Uri LatestPage = new($"{RepositoryUrl}/releases/latest");

    /// <summary>Seite mit den Neuerungen einer Version. Tags heißen immer "v" + Kurzform (siehe docs/RELEASING.md).</summary>
    public static Uri PageFor(Version version) => new($"{RepositoryUrl}/releases/tag/v{AppVersion.Display(version)}");

    /// <returns>Das Release oder null, wenn es keine installierbare EXE enthält (z. B. Vorabversion oder fehlende Datei).</returns>
    /// <exception cref="FormatException">Die Antwort ist kein GitHub-Release.</exception>
    public static AppRelease? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (AppVersion.Parse(tag) is not { } version) return null;
            if (IsTrue(root, "draft") || IsTrue(root, "prerelease")) return null;

            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), AssetName, StringComparison.Ordinal)) continue;
                if (asset.TryGetProperty("state", out var state) && state.GetString() != "uploaded") return null;
                long size = asset.GetProperty("size").GetInt64();
                string? digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (size is <= 0 or > MaxAssetBytes || digest is null) return null;
                var match = Sha256Digest().Match(digest);
                return match.Success ? new AppRelease(version, tag, size, match.Groups[1].Value.ToLowerInvariant()) : null;
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new FormatException("Unerwartete Antwort von GitHub.", ex);
        }
    }

    private static bool IsTrue(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"\Asha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Digest();
}
