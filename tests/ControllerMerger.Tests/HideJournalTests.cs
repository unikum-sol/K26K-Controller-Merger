using ControllerMerger.Core;

namespace ControllerMerger.Tests;

public sealed class HideJournalTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cm-journal-").FullName;
    private string JournalPath => Path.Combine(_dir, "hidhide.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void RoundTrip_AndEmptyJournalDeletesTheFile()
    {
        var journal = new HideJournal { Blacklist = [@"HID\A"], Whitelist = [@"\Device\X\App.exe"], WeActivated = true };
        journal.Save(JournalPath);
        var loaded = HideJournal.Load(JournalPath);
        Assert.True(journal.SameAs(loaded));
        Assert.False(loaded.IsDamaged);

        new HideJournal().Save(JournalPath);
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.True(HideJournal.Load(JournalPath).IsEmpty);
        Assert.False(HideJournal.Load(JournalPath).IsDamaged);
        new HideJournal().Save(Path.Combine(_dir, "missing", "hidhide.json")); // Ordner fehlt: nichts zu tun
    }

    [Fact]
    public void ReadsTheFormatOf14()
    {
        File.WriteAllText(JournalPath, """
            {
              "Blacklist": [ "HID\\VID_054C\\1", "USB\\VID_045E\\2" ],
              "Whitelist": [ "\\Device\\HarddiskVolume3\\K26KControllerMerger.exe" ],
              "WeActivated": true
            }
            """);
        var journal = HideJournal.Load(JournalPath);
        Assert.Equal([@"HID\VID_054C\1", @"USB\VID_045E\2"], journal.Blacklist);
        Assert.Single(journal.Whitelist);
        Assert.True(journal.WeActivated);

        // … und 1.4 muss nach einem fehlgeschlagenen Update auch das neue lesen können.
        journal.Save(JournalPath);
        string json = File.ReadAllText(JournalPath);
        Assert.Contains("\"Blacklist\"", json);
        Assert.Contains("\"Whitelist\"", json);
        Assert.Contains("\"WeActivated\"", json);
        Assert.DoesNotContain("IsDamaged", json);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")] // typisch nach einem Stromausfall
    [InlineData("{ \"Blacklist\": [ \"HID")]
    [InlineData("null")]
    public void DamagedFile_IsReported_AndKept(string content)
    {
        File.WriteAllText(JournalPath, content);
        var journal = HideJournal.Load(JournalPath);
        Assert.True(journal.IsDamaged);
        Assert.True(journal.IsEmpty);
        Assert.Equal(content, File.ReadAllText(JournalPath + ".bad"));
    }

    [Fact]
    public void Recover_ClaimsWhatTheAppHasHidden()
    {
        const string app = @"\Device\HarddiskVolume3\K26KControllerMerger.exe", steam = @"\Device\HarddiskVolume3\steam.exe";
        const string ds = @"HID\VID_054C&PID_0CE6\1", xbox = @"USB\VID_045E&PID_0B12\2";
        const string xboxHid = @"HID\VID_045E&PID_02FF&IG_00\3", foreign = @"HID\VID_1234&PID_5678\4";

        var all = HideJournal.Recover([ds.ToLowerInvariant(), xbox, xboxHid, foreign], [steam, app], active: true,
            [ds, xbox, @"HID\NOT\HIDDEN"], app.ToUpperInvariant());
        Assert.Equal([ds.ToLowerInvariant(), xbox, xboxHid], all.Blacklist);
        Assert.Equal([app], all.Whitelist);
        Assert.False(all.IsDamaged);
        Assert.False(all.WeActivated); // Ausschalten würde auch das fremde Gerät sichtbar machen

        // Kein Xbox-Controller versteckt → so ein Eintrag stammt nicht von der App.
        var none = HideJournal.Recover([xboxHid, foreign], [steam], active: true, [ds], ownPath: null);
        Assert.True(none.IsEmpty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Recover_SwitchesOffWhatOnlyTheAppUsed(bool active)
    {
        Assert.Equal(active, HideJournal.Recover([@"HID\A"], [], active, [@"HID\A"], ownPath: null).WeActivated);
        Assert.Equal(active, HideJournal.Recover([], [], active, [@"HID\A"], ownPath: null).WeActivated); // Absturz mitten im Verstecken
    }

    [Fact]
    public void MissingLists_AreEmpty()
    {
        File.WriteAllText(JournalPath, """{ "Blacklist": null, "Whitelist": [ null, "", "x", "X" ] }""");
        var journal = HideJournal.Load(JournalPath);
        Assert.Empty(journal.Blacklist);
        Assert.Equal(["x"], journal.Whitelist);
        Assert.False(journal.IsDamaged);
    }

    [Fact]
    public async Task BrieflyLockedFile_IsReadLater()
    {
        new HideJournal { Blacklist = [@"HID\A"] }.Save(JournalPath);
        var locked = File.Open(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var load = Task.Run(() => HideJournal.Load(JournalPath));
        await Task.Delay(250);
        Assert.False(load.IsCompleted);
        locked.Dispose();
        Assert.Equal([@"HID\A"], (await load).Blacklist);
    }

    [Fact]
    public void LockedFile_IsNotMistakenForEmpty()
    {
        new HideJournal { Blacklist = [@"HID\A"] }.Save(JournalPath);
        using var locked = File.Open(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => HideJournal.Load(JournalPath));
        Assert.False(File.Exists(JournalPath + ".bad"));
        Assert.ThrowsAny<Exception>(() => new HideJournal { Blacklist = [@"HID\B"] }.Save(JournalPath));
    }
}
