using System.Diagnostics;
using System.Text.Json;

namespace MHX.Distribution;

internal static class ToolUpdateHelper
{
    public static int Run(string requestPath, string installDirectory)
    {
        requestPath = Path.GetFullPath(requestPath);
        string directory = Path.GetDirectoryName(requestPath)!;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.IsPathFullyQualified(installDirectory) || Path.GetFileName(requestPath) != "request.json" ||
            !Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid operationId) || operationId == Guid.Empty ||
            !Installation.PhysicalDirectory(directory).Equals(Installation.PhysicalDirectory(AppContext.BaseDirectory), comparison) ||
            !File.Exists(Path.Combine(directory, ".mhx-tool-update")))
            throw new MhxException("The update helper must run from its own staged update directory.");
        string statusPath = Path.Combine(directory, "status.json");
        int result = 1;
        string? package = null;
        UpdateStatus status = new(Path.Combine(installDirectory, Installation.ExecutableName), operationId);
        FileStream? gate = null;
        try
        {
            if (new FileInfo(requestPath).Length > 16384)
                throw new MhxException("Invalid tool-update request.");
            ToolUpdateRequest request = JsonSerializer.Deserialize(File.ReadAllText(requestPath), ReleaseJsonContext.Default.ToolUpdateRequest)
                ?? throw new MhxException("Invalid tool-update request.");
            ReleaseValidation.StableVersion(request.Version);
            if (request.ParentId <= 0 || !Path.IsPathFullyQualified(request.Dotnet) || !Path.IsPathFullyQualified(request.Sdk))
                throw new MhxException("Invalid tool-update locations.");
            status.Version = request.Version;
            package = Path.Combine(directory, $"MHX.{request.Version}.nupkg");
            if (!ReleaseValidation.ValidHash(request.Sha256) || !AtomicInstall.Hash(package).Equals(request.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new MhxException("Tool-update package failed integrity verification.");
            File.WriteAllText(Path.Combine(directory, ".waiting-for-parent"), "");
            WaitForParent(request);
            gate = AtomicInstall.Lock(installDirectory);
            if (!status.OwnsHandoff()) throw new MhxException("This update handoff has been superseded.");
            if (!AtomicInstall.Hash(package).Equals(request.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new MhxException("Staged update package changed while waiting.");
            result = ToolPackageInstall.Install(installDirectory, directory, request.Version, request.Dotnet, request.Sdk);
            Console.Error.WriteLine(result == 0 ? $"Updated MHX .NET tool to {request.Version}." : "The SDK could not update MHX. Close other running MHX/MCP instances and retry.");
            return result;
        }
        catch (Exception)
        {
            result = 1;
            Console.Error.WriteLine("The MHX tool-update helper failed. Close other running instances and retry mhx update.");
            return 1;
        }
        finally
        {
            string state = result == 0 ? "completed" : "failed";
            try
            {
                status.FinishHandoff(state, result);
                LocalState.Write(statusPath, status.Receipt(state, result), ReleaseJsonContext.Default.UpdateReceipt);
            }
            finally { gate?.Dispose(); }
            // Keep only a small status record plus the helper's loaded files.
            if (package is not null && File.Exists(package)) File.Delete(package);
            foreach (string file in new[] { requestPath, Path.Combine(directory, "nuget.config") }) if (File.Exists(file)) File.Delete(file);
        }
    }

    private static void WaitForParent(ToolUpdateRequest request)
    {
        try
        {
            using Process parent = Process.GetProcessById(request.ParentId);
            if (parent.StartTime.ToUniversalTime().Ticks == request.ParentStartTicks && !parent.WaitForExit(60000))
                throw new MhxException("The updating process did not exit.");
        }
        catch (ArgumentException) { } // Parent already exited; PID reuse is checked above.
        catch (InvalidOperationException) { } // Exited between opening the process and reading its start time.
    }
}
