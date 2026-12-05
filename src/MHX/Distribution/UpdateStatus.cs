using System.Text.Json;

namespace MHX.Distribution;

// The stable receipt is per executable (including copied aliases), outside the SDK's
// replaceable .store. A selected handoff has its own result slot: even a helper
// that fails to acquire the installation lock can finish only its own attempt.
internal sealed class UpdateStatus(string executable, Guid id)
{
    public Guid Id => id;
    public string? Version { get; set; }
    internal static string PathFor(string executable) => executable + ".update-status.json";
    private static string ResultPath(string executable, Guid operation) => executable + $".update-{operation:N}.json";

    public UpdateReceipt Receipt(string state, int? exitCode = null) => new()
        { State = state, ExitCode = exitCode, OperationId = id, Version = Version };

    public void Record(string state, int? exitCode = null) =>
        LocalState.Write(PathFor(executable), Receipt(state, exitCode), ReleaseJsonContext.Default.UpdateReceipt);

    // The parent holds the directory lock for Begin through scheduling/completion.
    public void Begin()
    {
        var previous = Read(PathFor(executable));
        Record("running");
        if (previous is { State: "scheduled", OperationId: Guid old }) File.Delete(ResultPath(executable, old));
    }

    private bool Selected() => Read(PathFor(executable)) is { State: "scheduled", OperationId: var current } && current == id;
    public bool OwnsHandoff() => Selected() && !LocalState.Exists(ResultPath(executable, id));

    public void FinishHandoff(string state, int exitCode)
    {
        if (!OwnsHandoff()) return;
        string result = ResultPath(executable, id);
        LocalState.Write(result, Receipt(state, exitCode), ReleaseJsonContext.Default.UpdateReceipt, overwrite: false);
        if (!Selected()) File.Delete(result); // A new parent superseded this failed/late helper.
    }

    public static UpdateReceipt Latest(string executable)
    {
        UpdateReceipt? receipt = Read(PathFor(executable));
        if (receipt is null) return new() { State = "none" };
        if (receipt.State == "scheduled")
        {
            var final = Read(ResultPath(executable, receipt.OperationId!.Value));
            if (final is not null)
                return final.State is ("completed" or "failed") && final.OperationId == receipt.OperationId ? final :
                    throw new MhxException("Invalid handoff result for this installation.");
        }
        return receipt;
    }

    private static UpdateReceipt? Read(string path)
    {
        UpdateReceipt receipt;
        try
        {
            if (!LocalState.Exists(path)) return null;
            receipt = LocalState.Read(path, ReleaseJsonContext.Default.UpdateReceipt);
        }
        catch (FileNotFoundException) { return null; } // A newer update retired a finished result.
        if (receipt.OperationId is null || receipt.OperationId == Guid.Empty || !(receipt.State switch
            {
                "running" or "scheduled" => receipt.ExitCode is null,
                "completed" => receipt.ExitCode == 0,
                "failed" => receipt.ExitCode is not null and not 0,
                _ => false,
            })) throw new MhxException("Invalid update status record.");
        if (receipt.Version is not null) ReleaseValidation.StableVersion(receipt.Version);
        return receipt;
    }

    public static int Print(string executable)
    {
        UpdateReceipt receipt = Latest(executable);
        Console.WriteLine(JsonSerializer.Serialize(receipt, ReleaseJsonContext.Default.UpdateReceipt));
        return 0;
    }
}
