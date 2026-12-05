using System.Text.Json;
using MHX.Distribution;

namespace MHX.Tests;

public sealed class UpdateStatusTests
{
    [Fact]
    public void StatusIsPerInstallationAndOnlyFollowsItsLatestHandoff()
    {
        using TestFiles files = new();
        string a = files.Write("one/mhx", "a"), b = files.Write("two/mhx", "b");
        UpdateStatus first = new(a, Guid.NewGuid()) { Version = "1.2.3" };
        first.Begin();
        Assert.Equal("running", UpdateStatus.Latest(a).State);
        first.Record("scheduled");
        Assert.True(first.OwnsHandoff());
        Assert.Equal("none", UpdateStatus.Latest(b).State);
        var pending = UpdateStatus.Latest(a);
        Assert.Equal("scheduled", pending.State);
        Assert.Null(pending.ExitCode);
        using (AtomicInstall.Lock(Path.GetDirectoryName(a)!)) first.FinishHandoff("failed", 42);
        Assert.Equal(42, UpdateStatus.Latest(a).ExitCode);
        Assert.False(first.OwnsHandoff());
        UpdateStatus second = new(a, Guid.NewGuid()) { Version = "1.2.4" };
        second.Begin();
        second.Record("scheduled");
        Assert.False(first.OwnsHandoff());
        Assert.True(second.OwnsHandoff());
        first.FinishHandoff("failed", 1); // A late helper cannot change a later attempt.
        Assert.Equal("scheduled", UpdateStatus.Latest(a).State);
        second.FinishHandoff("completed", 0);
        Assert.Equal("1.2.4", UpdateStatus.Latest(a).Version);
        Assert.Equal(0, UpdateStatus.Latest(a).ExitCode);
    }

    [Fact]
    public async Task StatusCommandReportsJsonWithoutRequiringAProfileOrFeed()
    {
        using TestFiles files = new();
        string directory = Path.Combine(files.Directory, "isolated");
        Directory.CreateDirectory(directory);
        foreach (string source in Directory.EnumerateFiles(Path.GetDirectoryName(TestFiles.Launcher)!))
            File.Copy(source, Path.Combine(directory, Path.GetFileName(source)));
        string executable = Path.Combine(directory, Installation.ExecutableName);
        UpdateStatus status = new(executable, Guid.NewGuid());
        status.Record("failed", 130);
        var result = await files.Run(["update", "--status"], new() { ["MHX_CONFIG"] = "relative", ["PATH"] = "" }, executable);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Assert.Equal("failed", json.RootElement.GetProperty("state").GetString());
        Assert.Equal(130, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.False(File.Exists(Path.Combine(directory, ".mhx-update.lock")));
    }
}
