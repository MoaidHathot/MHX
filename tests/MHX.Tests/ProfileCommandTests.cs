using System.Text.Json;

namespace MHX.Tests;

public sealed class ProfileCommandTests
{
    [Fact]
    public async Task ExplainUsesActualSelectionAndStopsBeforeRunningTheTool()
    {
        using TestFiles files = new();
        string named = files.Profile(new { command = TestFiles.Probe, arguments = new[] { "fixed-private" } }, "profiles/server.mhx");
        var result = await files.Run(["--mhx-explain", "--mhx-profile", "server", "caller-private"],
            new() { ["MHX_CONFIG"] = "invalid-relative-override", ["PROBE_VALUE"] = "env-private" });
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        Assert.Contains("named profile", result.Output);
        Assert.Contains(named, result.Output);
        Assert.Contains(TestFiles.Probe, result.Output);
        foreach (string value in new[] { "fixed-private", "caller-private", "env-private" }) Assert.DoesNotContain(value, result.Output);

        files.Write("override.mhx", "{\"command\":\"missing-private-executable\"}");
        result = await files.Run(["--mhx-explain"], new() { ["MHX_CONFIG"] = Path.Combine(files.Directory, "override.mhx") });
        Assert.Equal(127, result.Exit);
        Assert.Contains("MHX_CONFIG", result.Output);
        Assert.Contains("Looking up executable", result.Output);
        Assert.DoesNotContain("missing-private-executable", result.Output + result.Error);
    }

    [Fact]
    public async Task ExplainDiscoversSdkWithoutExecutingThePackageOrShowingPrivateValues()
    {
        using TestFiles files = new();
        files.Write("sdk/11.0.123/dotnet.dll", "fixture");
        string config = files.Profile(new { kind = "dotnet-tool", dotnet = "${env:MY_HOST}", sources = new[] { "private-source" } });
        var result = await files.Run(["--mhx-explain", "--mhx-config", config, "private-package"], new()
        {
            ["MY_HOST"] = TestFiles.Probe, ["PROBE_SDK_LIST"] = $"11.0.123 [{Path.Combine(files.Directory, "sdk")}]",
        });
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        Assert.Contains("Selected SDK: 11.0.123", result.Output);
        Assert.DoesNotContain(TestFiles.Probe, result.Output);
        Assert.DoesNotContain("private-package", result.Output);
        Assert.DoesNotContain("private-source", result.Output);
    }

    [Fact]
    public async Task ValidationIsStaticAndReportsAmbiguityAndAllInvalidFiles()
    {
        using TestFiles files = new();
        string profile = files.Profile(new { kind = "dotnet-tool", dotnet = "absent", nugetConfig = "missing.config",
            arguments = new[] { "${env:NOT_AVAILABLE}", "$${escaped}" } }, "profiles/server.mhx");
        var result = await files.Run(["--mhx-validate", profile]);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        string bad = files.Write("profiles/invalid.mhx", "{\n  \"command\": !private-value\n}");
        files.Write("profiles/server.shim", "path = absent");
        files.Profile(new { command = "${unknown}" }, "profiles/template.mhx");
        result = await files.Run(["--mhx-validate", "profiles"]);
        Assert.Equal(1, result.Exit);
        Assert.Contains(Path.GetFileName(bad) + ":2:14:", result.Error);
        Assert.Contains("Both .mhx and .shim", result.Error);
        Assert.Contains("Unknown configuration placeholder", result.Error);
        Assert.DoesNotContain("private-value", result.Error);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("vscode")]
    [InlineData("opencode")]
    public async Task ExportedEntryLaunchesWithNoProfileHomeOrSearchPath(string format)
    {
        using TestFiles files = new();
        string config = files.Profile(new { command = TestFiles.Probe, arguments = new[] { "fixed-private" } }, "profiles with spaces/server.mhx");
        var result = await files.Run(["--mhx-export-mcp", format, "--mhx-profile", "server"], new() { ["MHX_HOME"] = Path.GetDirectoryName(config) });
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        Assert.DoesNotContain("fixed-private", result.Output);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement root = document.RootElement;
        JsonElement entry = (format switch { "claude" => root.GetProperty("mcpServers"), "vscode" => root.GetProperty("servers"),
            _ => root.GetProperty("mcp").GetProperty("servers") }).GetProperty("server");
        string[] argv;
        if (format == "opencode")
        {
            Assert.Equal("local", entry.GetProperty("type").GetString());
            argv = entry.GetProperty("command").EnumerateArray().Select(arg => arg.GetString()!).ToArray();
        }
        else
        {
            if (format == "vscode") Assert.Equal("stdio", entry.GetProperty("type").GetString());
            argv = [entry.GetProperty("command").GetString()!, .. entry.GetProperty("args").EnumerateArray().Select(arg => arg.GetString()!)];
        }
        Assert.True(Path.IsPathFullyQualified(argv[0]));
        Assert.Equal(new[] { "--mhx-config", config }, argv[^2..]);
        var launched = await files.Run(argv[1..], new() { ["MHX_HOME"] = null, ["MHX_CONFIG"] = "invalid", ["PATH"] = "" }, argv[0]);
        Assert.Equal(23, launched.Exit);
        Assert.Contains("fixed-private", launched.Error);
    }

    [Fact]
    public async Task ManagementOptionsAfterSelectionAreLiteralTargetArguments()
    {
        using TestFiles files = new();
        string config = files.Profile(new { command = TestFiles.Probe });
        string[] arguments = ["--mhx-explain", "--mhx-validate", "--mhx-export-mcp", "--mhx-alias", "update", "--status"];
        var result = await files.Run(["--mhx-config", config, .. arguments]);
        Assert.Equal(23, result.Exit);
        using JsonDocument document = JsonDocument.Parse(result.Error);
        Assert.Equal(arguments, document.RootElement.GetProperty("args").EnumerateArray().Select(x => x.GetString()));
    }
}
