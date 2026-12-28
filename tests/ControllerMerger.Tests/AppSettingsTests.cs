using ControllerMerger.Core;

namespace ControllerMerger.Tests;

public class AppSettingsTests
{
    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var s = new AppSettings
        {
            StickDeadzonePercent = 12, StickMode = StickMergeMode.PerAxis, InvertRightY = true,
            PollingIntervalMs = 2, Theme = ThemePreference.Dark, DisabledDevices = ["a|b"],
        };
        var r = AppSettings.FromJson(s.ToJson());
        Assert.Equal(12, r.StickDeadzonePercent);
        Assert.Equal(StickMergeMode.PerAxis, r.StickMode);
        Assert.True(r.InvertRightY);
        Assert.Equal(2, r.PollingIntervalMs);
        Assert.Equal(ThemePreference.Dark, r.Theme);
        Assert.Equal(["a|b"], r.DisabledDevices);
    }

    [Fact]
    public void Garbage_FallsBackToDefaults()
    {
        var r = AppSettings.FromJson("{ this is not json");
        Assert.Equal(8, r.StickDeadzonePercent);
        Assert.Equal(StickMergeMode.PerStick, r.StickMode);
    }

    [Fact]
    public void InvalidValues_AreNormalized()
    {
        var r = AppSettings.FromJson("""{ "stickDeadzonePercent": 400, "pollingIntervalMs": 3 }""");
        Assert.Equal(40, r.StickDeadzonePercent);
        Assert.Equal(4, r.PollingIntervalMs);
    }

    [Fact]
    public void ToMergeOptions_MapsInversionFlags()
    {
        var o = new AppSettings { InvertLeftX = true, InvertRightY = true }.ToMergeOptions();
        Assert.Equal(AxisInversion.LeftX | AxisInversion.RightY, o.Inversion);
    }

    [Fact]
    public void UnknownEnumValues_KeepAllOtherSettings()
    {
        // Etwa nach der Rückkehr von einer neueren Version, die weitere Farbschemas und Sprachen kennt.
        var r = AppSettings.FromJson("""
            { "theme": "HighContrast", "language": "French", "stickMode": { "x": [1, 2] }, "stickDeadzonePercent": 12, "updateIntervalDays": 5 }
            """);
        Assert.Equal(ThemePreference.System, r.Theme);
        Assert.Null(r.Language);
        Assert.Equal(StickMergeMode.PerStick, r.StickMode);
        Assert.Equal(12, r.StickDeadzonePercent);
        Assert.Equal(7, r.UpdateIntervalDays);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.English)]
    public void Language_RoundTrips(UiLanguage? language) =>
        Assert.Equal(language, AppSettings.FromJson(new AppSettings { Language = language }.ToJson()).Language);

    [Fact]
    public void SettingsFrom13_LoadUnchanged_AndGetUpdateDefaults()
    {
        var r = AppSettings.FromJson("""
            { "stickMode": "PerAxis", "pollingIntervalMs": 2, "autostart": true, "theme": "Dark", "language": "English",
              "setupCompleted": true, "hiddenDevices": ["HID\\VID_054C\\1"] }
            """);
        Assert.Equal(StickMergeMode.PerAxis, r.StickMode);
        Assert.Equal(ThemePreference.Dark, r.Theme);
        Assert.Equal(UiLanguage.English, r.Language);
        Assert.True(r.Autostart);
        Assert.Equal([@"HID\VID_054C\1"], r.HiddenDevices);
        Assert.Equal(7, r.UpdateIntervalDays);
        Assert.Null(r.LastUpdateCheck);
    }

    [Fact]
    public void LastUpdateCheck_RoundTrips_AndIgnoresGarbage()
    {
        var time = new DateTimeOffset(2026, 12, 25, 16, 5, 9, TimeSpan.FromHours(1));
        var r = AppSettings.FromJson(new AppSettings { LastUpdateCheck = time }.ToJson());
        Assert.Equal(time.ToUniversalTime(), r.LastUpdateCheck);
        Assert.Equal("2026-12-25T15:05:09Z", r.UpdateLastCheck);

        Assert.Null(AppSettings.FromJson("""{ "updateLastCheck": "gestern" }""").LastUpdateCheck);
    }

    [Fact]
    public void BrokenFile_IsKeptAsCopy()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, "{ broken");
            Assert.Equal(8, AppSettings.Load(path).StickDeadzonePercent);
            Assert.Equal("{ broken", File.ReadAllText(path + ".bad"));
        }
        finally { File.Delete(path); File.Delete(path + ".bad"); }
    }

    [Fact]
    public async Task BrieflyLockedFile_IsNotMistakenForMissingSettings()
    {
        string dir = Directory.CreateTempSubdirectory("cm-settings-").FullName;
        try
        {
            string path = Path.Combine(dir, "settings.json");
            new AppSettings { StickDeadzonePercent = 21 }.Save(path);
            var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var load = Task.Run(() => AppSettings.Load(path));
            await Task.Delay(250);
            Assert.False(load.IsCompleted);
            locked.Dispose();
            Assert.Equal(21, (await load).StickDeadzonePercent);
            Assert.False((await load).IsUnread);
            Assert.False(File.Exists(path + ".bad"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void FileThatStaysLocked_IsReported_BecauseSavingWouldReplaceIt()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid() + ".json");
        try
        {
            Assert.False(AppSettings.Load(path).IsUnread); // fehlt: erster Start
            new AppSettings { StickDeadzonePercent = 21 }.Save(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var settings = AppSettings.Load(path);
                Assert.True(settings.IsUnread);
                Assert.Equal(8, settings.StickDeadzonePercent);
                Assert.DoesNotContain("unread", settings.ToJson(), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Save_And_Load_File()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid() + ".json");
        try
        {
            new AppSettings { TriggerDeadzonePercent = 9 }.Save(path);
            Assert.Equal(9, AppSettings.Load(path).TriggerDeadzonePercent);
        }
        finally { File.Delete(path); }
    }
}
