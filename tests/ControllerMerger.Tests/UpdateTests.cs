using System.Security.Cryptography;
using System.Text.Json;
using ControllerMerger.Core.Updates;

namespace ControllerMerger.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("v1.3", "1.3.0.0")]
    [InlineData("1.3.0", "1.3.0.0")]
    [InlineData("V1.10.2", "1.10.2.0")]
    [InlineData("1.3.0.4", "1.3.0.4")]
    public void Parse_AcceptsTagsAndFileVersions(string text, string expected) =>
        Assert.Equal(Version.Parse(expected), AppVersion.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1")]
    [InlineData("v1.4-beta")]
    [InlineData(" v1.4")]
    [InlineData("v1.4\n")]
    [InlineData("v+1.4")]
    [InlineData("v1.4/../../x")]
    [InlineData("v1.4.0.0.0")]
    [InlineData("v99999999999.1")]
    public void Parse_RejectsEverythingElse(string? text) => Assert.Null(AppVersion.Parse(text));

    [Theory]
    [InlineData("1.4.0.0", "1.4")]
    [InlineData("1.4", "1.4")]
    [InlineData("1.4.2", "1.4.2")]
    [InlineData("1.4.0.1", "1.4.0.1")]
    public void Display_DropsTrailingZeros(string version, string expected) =>
        Assert.Equal(expected, AppVersion.Display(Version.Parse(version)));
}

public class UpdatePolicyTests
{
    private static DateTimeOffset Local(int day, int hour) => new(new DateTime(2026, 12, day, hour, 0, 0, DateTimeKind.Local));

    [Theory]
    [InlineData(1, false)]
    [InlineData(7, false)]
    [InlineData(30, false)]
    public void IsDue_SameDay_No(int interval, bool expected) =>
        Assert.Equal(expected, UpdatePolicy.IsDue(interval, Local(10, 1), Local(10, 23)));

    [Fact]
    public void IsDue_CountsCalendarDays()
    {
        Assert.True(UpdatePolicy.IsDue(1, Local(10, 23), Local(11, 8)));   // täglich: neuer Tag genügt
        Assert.False(UpdatePolicy.IsDue(7, Local(10, 8), Local(16, 23)));
        Assert.True(UpdatePolicy.IsDue(7, Local(10, 23), Local(17, 0)));
    }

    [Fact]
    public void IsDue_NeverCheckedOrClockTurnedBack_Yes_Off_Never()
    {
        Assert.True(UpdatePolicy.IsDue(30, null, Local(10, 8)));
        Assert.True(UpdatePolicy.IsDue(30, Local(20, 8), Local(10, 8)));
        Assert.False(UpdatePolicy.IsDue(0, null, Local(10, 8)));
    }

    [Theory]
    [InlineData("1.4", "1.3.0.0", true)]
    [InlineData("1.10", "1.9.0.0", true)]
    [InlineData("1.4", "1.4.0.0", false)]
    [InlineData("1.4.0", "1.4", false)]
    [InlineData("1.3", "1.4.0.0", false)]
    public void IsNewer_IgnoresMissingParts(string candidate, string current, bool expected) =>
        Assert.Equal(expected, UpdatePolicy.IsNewer(Version.Parse(candidate), Version.Parse(current)));

    [Fact]
    public void ShouldNotify_OncePerVersion()
    {
        var current = new Version(1, 4);
        Assert.True(UpdatePolicy.ShouldNotify(new Version(1, 5), current, null));
        Assert.False(UpdatePolicy.ShouldNotify(new Version(1, 5), current, "1.5"));
        Assert.True(UpdatePolicy.ShouldNotify(new Version(1, 6), current, "1.5"));
        Assert.True(UpdatePolicy.ShouldNotify(new Version(1, 5), current, "kaputt"));
        Assert.False(UpdatePolicy.ShouldNotify(new Version(1, 4), current, null));
        Assert.False(UpdatePolicy.ShouldNotify(null, current, null));
    }
}

public class ReleaseFeedTests
{
    private const string Hash = "fdb8708b6394c0164fbd927ff72da68c5e27fa3d4c10b348e4e24c28fa094df9";

    private static string Json(string tag = "v1.5", string name = "K26KControllerMerger.exe", string? digest = "sha256:" + Hash,
        long size = 77_200_732, bool draft = false, bool prerelease = false, string state = "uploaded") =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag, draft, prerelease, html_url = "https://evil.example/",
            assets = new object[]
            {
                new { name = "K26KControllerMerger.exe.sha256", state = "uploaded", size = 90L, digest = "sha256:" + new string('0', 64), browser_download_url = "https://evil.example/" },
                new { name, state, size, digest, browser_download_url = "https://evil.example/x.exe" },
            },
        });

    [Fact]
    public void Parse_ReadsVersionSizeAndHash_ButNeverTheAddress()
    {
        var release = ReleaseFeed.Parse(Json(digest: "sha256:" + Hash.ToUpperInvariant()))!;
        Assert.Equal(new Version(1, 5, 0, 0), release.Version);
        Assert.Equal(77_200_732, release.Size);
        Assert.Equal(Hash, release.Sha256);
        Assert.Equal("https://github.com/unikum-sol/K26K-Controller-Merger/releases/download/v1.5/K26KControllerMerger.exe",
            release.DownloadUri.AbsoluteUri);
        Assert.Equal("https://github.com/unikum-sol/K26K-Controller-Merger/releases/tag/v1.5", ReleaseFeed.PageFor(release.Version).AbsoluteUri);
    }

    [Fact]
    public void Parse_IgnoresReleasesThatCannotBeInstalled()
    {
        Assert.Null(ReleaseFeed.Parse(Json(tag: "v1.5-beta")));
        Assert.Null(ReleaseFeed.Parse(Json(tag: "nightly")));
        Assert.Null(ReleaseFeed.Parse(Json(draft: true)));
        Assert.Null(ReleaseFeed.Parse(Json(prerelease: true)));
        Assert.Null(ReleaseFeed.Parse(Json(name: "Other.exe")));
        Assert.Null(ReleaseFeed.Parse(Json(digest: null)));
        Assert.Null(ReleaseFeed.Parse(Json(digest: "md5:" + Hash)));
        Assert.Null(ReleaseFeed.Parse(Json(digest: "sha256:abc")));
        Assert.Null(ReleaseFeed.Parse(Json(size: 0)));
        Assert.Null(ReleaseFeed.Parse(Json(size: ReleaseFeed.MaxAssetBytes + 1)));
        Assert.Null(ReleaseFeed.Parse(Json(state: "starter")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "tag_name": 5, "assets": [] }""")]
    [InlineData("""{ "tag_name": "v1.5" }""")]
    [InlineData("""{ "tag_name": "v1.5", "assets": [ { "name": "K26KControllerMerger.exe", "size": "x" } ] }""")]
    public void Parse_ReportsForeignAnswers(string json) => Assert.Throws<FormatException>(() => ReleaseFeed.Parse(json));
}

public class UpdateVerifierTests
{
    // Die Core-DLL trägt dieselbe Produkt- und Versionsangabe wie die EXE (Directory.Build.props).
    private static readonly string File = typeof(AppVersion).Assembly.Location;
    private static readonly Version Actual = AppVersion.Normalize(typeof(AppVersion).Assembly.GetName().Version!);
    private static readonly Version Older = new(1, 0);

    private static AppRelease Release(Version? version = null, long? size = null, string? hash = null) => new(
        version ?? Actual, "v1", size ?? new FileInfo(File).Length,
        hash ?? Convert.ToHexString(SHA256.HashData(System.IO.File.ReadAllBytes(File))));

    [Fact]
    public void Verify_AcceptsExactlyTheAnnouncedFile() =>
        Assert.Equal(UpdateVerification.Ok, UpdateVerifier.Verify(File, Release(), Older));

    [Fact]
    public void Verify_RejectsEveryMismatch()
    {
        Assert.Equal(UpdateVerification.WrongSize, UpdateVerifier.Verify(File, Release(size: 1), Older));
        Assert.Equal(UpdateVerification.WrongHash, UpdateVerifier.Verify(File, Release(hash: new string('0', 64)), Older));
        Assert.Equal(UpdateVerification.WrongVersion, UpdateVerifier.Verify(File, Release(version: new(99, 0, 0, 0)), Older));
        Assert.Equal(UpdateVerification.WrongVersion, UpdateVerifier.Verify(File, Release(), Actual)); // nicht neuer
        Assert.Equal(UpdateVerification.WrongProduct, UpdateVerifier.VerifyIdentity("Fremd", Actual, Release(), Older));
        Assert.Equal(UpdateVerification.WrongProduct, UpdateVerifier.VerifyIdentity(null, Actual, Release(), Older));
    }
}
