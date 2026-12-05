using MHX.Configuration;
using MHX.Distribution;

namespace MHX.Tests;

public sealed class AliasTests
{
    private static LauncherLocation Launcher(TestFiles files) => LauncherLocation.FromPaths(files.Write(Installation.ExecutableName, "first image"), "");
    private static string Target(TestFiles files, string name) => Path.Combine(files.Directory, name + (OperatingSystem.IsWindows() ? ".exe" : ""));

    [Fact]
    public void PreviewAndRefreshOnlyOwnedCopiesAndPreserveLiveProfiles()
    {
        using TestFiles files = new();
        var launcher = Launcher(files);
        ManagedAliases.Sync(launcher, dryRun: true);
        Assert.Single(Directory.GetFiles(files.Directory)); // Even the directory lock was not created.
        Dictionary<string, string> env = new() { ["MHX_HOME"] = Path.Combine(files.Directory, "profiles"), ["MHX_CONFIG"] = "unused" };
        string first = files.Write("profiles/first.mhx", "{\"command\":\"old\"}"), second = files.Write("second.shim", "path = second");
        ManagedAliases.Add(launcher, "first", env);
        ManagedAliases.Add(launcher, "second", env);
        string a = Target(files, "first"), b = Target(files, "second"), unrelated = files.Write("external-tool", "unmanaged");
        Assert.Equal("first image", File.ReadAllText(a));
        File.WriteAllText(first, "{\"command\":\"edited\"}");
        File.WriteAllText(launcher.Path, "second image");
        File.Delete(b);
        var before = Directory.GetFiles(files.Directory).ToDictionary(path => path, AtomicInstall.Hash);
        ManagedAliases.Sync(launcher, dryRun: true);
        Assert.False(File.Exists(b));
        Assert.Equal(before, Directory.GetFiles(files.Directory).ToDictionary(path => path, AtomicInstall.Hash));
        ManagedAliases.Sync(launcher, dryRun: false);
        Assert.Equal("second image", File.ReadAllText(a));
        Assert.Equal("second image", File.ReadAllText(b));
        Assert.Equal("unmanaged", File.ReadAllText(unrelated));
        Assert.Equal("edited", ProfileReader.Read(first).Command);
        Assert.Equal("second", ProfileReader.Read(second).Command);
    }

    [Fact]
    public void ExistingAndModifiedFilesAreNeverAdoptedOrOverwritten()
    {
        using TestFiles files = new();
        var launcher = Launcher(files);
        string target = Target(files, "tool");
        files.Write("tool.shim", "path = tool");
        File.Copy(launcher.Path, target); // Equal bytes are not proof of ownership.
        Assert.Throws<MhxException>(() => ManagedAliases.Add(launcher, "tool", []));
        File.Delete(target);
        ManagedAliases.Add(launcher, "tool", []);
        File.WriteAllText(target, "replacement owned by someone else");
        Assert.Throws<MhxException>(() => ManagedAliases.Sync(launcher, dryRun: true));
        Assert.Throws<MhxException>(() => ManagedAliases.Sync(launcher, dryRun: false));
        Assert.Equal("replacement owned by someone else", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("MHX")]
    [InlineData("../tool")]
    [InlineData("nul")]
    [InlineData("com1.test")]
    [InlineData("tool.mhx")]
    public void InvalidNamesCannotCreateTargets(string name)
    {
        using TestFiles files = new();
        var launcher = Launcher(files);
        Assert.Throws<MhxException>(() => ManagedAliases.Add(launcher, name, []));
        Assert.Single(Directory.GetFiles(files.Directory));
    }

    [Fact]
    public void SyncRecoversInterruptedMetadataAndRejectsDowngradingAnIndividuallyUpdatedAlias()
    {
        using TestFiles files = new();
        var launcher = Launcher(files);
        files.Write("tool.shim", "path = tool");
        ManagedAliases.Add(launcher, "tool", []);
        string target = Target(files, "tool");
        var record = ManagedAliases.Find(target)!;
        string stage = files.Write("next", "future image");
        NativeInstallState future = new() { Sha256 = AtomicInstall.Hash(stage), Version = "99.0.0" };
        // The metadata was flushed before the swap, but the process stopped there.
        string marker = Assert.Single(Directory.GetFiles(files.Directory, ".mhx-alias-*.json"));
        LocalState.Write(marker, new AliasRecord { Image = future, Previous = record.Image }, ReleaseJsonContext.Default.AliasRecord);
        ManagedAliases.Sync(launcher, dryRun: false);
        Assert.Null(ManagedAliases.Find(target)!.Previous);
        ManagedAliases.Replace(target, stage, record, future);
        Assert.Throws<MhxException>(() => ManagedAliases.Sync(launcher, dryRun: false));
        Assert.Equal("future image", File.ReadAllText(target));
    }
}
