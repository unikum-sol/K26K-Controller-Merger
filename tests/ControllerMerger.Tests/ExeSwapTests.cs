using System.Diagnostics;
using ControllerMerger.Core.Updates;

namespace ControllerMerger.Tests;

/// <summary>Der Tausch wird mit einer wirklich laufenden EXE geprüft (Kopie von cmd.exe in einem eigenen Ordner).</summary>
public sealed class ExeSwapTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cm-swap-").FullName;
    private readonly string _exe;
    private Process? _running;

    public ExeSwapTests()
    {
        _exe = Path.Combine(_dir, "App.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), _exe);
    }

    public void Dispose()
    {
        if (_running is not null)
        {
            _running.Kill(entireProcessTree: true);
            _running.WaitForExit();
            _running.Dispose();
        }
        Directory.Delete(_dir, recursive: true);
    }

    private void Run() => _running = Process.Start(new ProcessStartInfo(_exe, "/k")
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
    });

    private ExeSwap Prepare(string content = "new")
    {
        var swap = new ExeSwap(_exe);
        swap.CreateStaging();
        File.WriteAllText(swap.StagedPath, content);
        return swap;
    }

    private string[] Entries => Directory.GetFileSystemEntries(_dir).Select(p => Path.GetFileName(p)!).Order().ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Apply_ReplacesExe_AndRollbackRestoresIt(bool running)
    {
        long original = new FileInfo(_exe).Length;
        if (running) Run();
        var swap = Prepare();

        swap.Apply();
        Assert.Equal("new", File.ReadAllText(_exe));
        Assert.Equal(original, new FileInfo(swap.OldPath).Length);
        Assert.False(Directory.Exists(swap.StagingDirectory));

        swap.Rollback();
        Assert.Equal(original, new FileInfo(_exe).Length);
        Assert.Equal(["App.exe"], Entries);
        if (running) Assert.False(_running!.HasExited);
    }

    [Fact]
    public void Apply_DoesNotCopyTheInternetMark()
    {
        File.WriteAllText(_exe + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        Prepare().Apply();
        Assert.False(File.Exists(_exe + ":Zone.Identifier"));
    }

    [Fact]
    public void Apply_WithoutNewExe_ChangesNothing()
    {
        var swap = new ExeSwap(_exe);
        Assert.Throws<FileNotFoundException>(swap.Apply);
        Assert.Equal(["App.exe"], Entries);
    }

    [Fact]
    public void Apply_WhenNewExeIsLocked_KeepsTheOldOne()
    {
        long original = new FileInfo(_exe).Length;
        var swap = Prepare();
        using (File.Open(swap.StagedPath, FileMode.Open, FileAccess.Read, FileShare.Read)) // z. B. ein Virenscanner
            Assert.ThrowsAny<IOException>(swap.Apply);
        Assert.Equal(original, new FileInfo(_exe).Length);
        Assert.False(File.Exists(swap.OldPath));
    }

    [Fact]
    public void IsPossible_ForRunningExe_LeavesNothingBehind()
    {
        Run();
        Assert.True(ExeSwap.IsPossible(_exe));
        Assert.False(ExeSwap.IsPossible(Path.Combine(_dir, "missing", "App.exe")));
        Assert.Equal(["App.exe"], Entries);
    }

    [Fact]
    public void IsPossible_WhenExeCannotBeRenamed_No()
    {
        using var locked = File.Open(_exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(ExeSwap.IsPossible(_exe));
    }

    [Fact]
    public void CleanUp_RemovesOldExe_ButNotWhileItRuns()
    {
        Run();
        var swap = Prepare();
        swap.Apply();
        Assert.False(ExeSwap.CleanUp(_exe, DateTime.UtcNow)); // die alte EXE läuft noch
        Assert.True(File.Exists(swap.OldPath));

        _running!.Kill(entireProcessTree: true);
        _running.WaitForExit();
        Assert.True(SpinWait.SpinUntil(() => ExeSwap.CleanUp(_exe, DateTime.UtcNow), TimeSpan.FromSeconds(5)));
        Assert.Equal(["App.exe"], Entries);
    }

    [Fact]
    public void CleanUp_LeavesRunningUpdatesAndForeignFilesAlone()
    {
        var swap = Prepare();
        File.WriteAllText(Path.Combine(_dir, "Other.exe.old-1"), "");
        Assert.False(ExeSwap.CleanUp(_exe, DateTime.UtcNow));
        Assert.True(File.Exists(swap.StagedPath));

        Assert.True(ExeSwap.CleanUp(_exe, DateTime.UtcNow.AddHours(2)));
        Assert.Equal(["App.exe", "Other.exe.old-1"], Entries);
    }
}
