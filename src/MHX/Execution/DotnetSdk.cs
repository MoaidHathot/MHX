using System.Diagnostics;

namespace MHX.Execution;

internal static class DotnetSdk
{
    public static string Find(string dotnet, Dictionary<string, string> environment)
    {
        if (OperatingSystem.IsWindows())
            return Select(WindowsCapture.SdkList(new LaunchPlan(dotnet, ["--list-sdks"], Directory.GetCurrentDirectory(), environment)));
        return Select(UnixSdkList(dotnet, environment, SdkCapture.Deadline).GetAwaiter().GetResult());
    }

    internal static async Task<string> UnixSdkList(string dotnet, Dictionary<string, string> environment, TimeSpan limit)
    {
        ProcessStartInfo start = new(dotnet)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, CreateNoWindow = true,
        };
        start.ArgumentList.Add("--list-sdks");
        start.Environment.Clear();
        foreach ((string key, string value) in environment) start.Environment[key] = value;
        using CancellationTokenSource deadline = new(limit);
        using Process process = Process.Start(start) ?? throw new MhxException("Unable to start .NET SDK discovery.");
        try
        {
            process.StandardInput.Close();
            using StreamReader stdout = process.StandardOutput, stderr = process.StandardError;
            Task<string> output = SdkCapture.Read(stdout, deadline, retain: true);
            Task<string> errors = SdkCapture.Read(stderr, deadline, retain: false);
            // Process exit and pipe EOF are independent (a descendant may hold a writer).
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, errors);
            deadline.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new MhxException(".NET SDK discovery failed.");
            return await output;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { throw new MhxException(SdkCapture.LimitError); }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
    }

    internal static string Select(string listing)
    {
        // The host returns SDKs in version order, as used by the official dnx
        // scripts. Invoke the selected SDK explicitly to bypass global.json.
        string? selected = null;
        foreach (string raw in listing.Split('\n'))
        {
            string line = raw.Trim();
            int space = line.IndexOf(' ');
            int bracket = line.IndexOf('[');
            if (space <= 0 || bracket <= space || !line.EndsWith(']')) continue;
            string version = line[..space];
            if (!Version.TryParse(version.Split('-')[0], out Version? parsed) || parsed.Major < 11) continue;
            if (version.IndexOfAny(['/', '\\', ':']) >= 0) continue;
            string directory = line[(bracket + 1)..^1];
            if (!Path.IsPathFullyQualified(directory)) continue;
            string dll = Path.Combine(directory, version, "dotnet.dll");
            if (File.Exists(dll)) selected = dll;
        }
        return selected ?? throw new MhxException("The dotnet-tool backend requires an installed .NET SDK 11 or later.");
    }
}
