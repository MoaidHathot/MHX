using System.Text;

namespace MHX.Execution;

internal static class SdkCapture
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    public const string LimitError = ".NET SDK discovery timed out or exceeded its output limit.";

    // One limit per stream; stderr is drained and counted but never retained.
    public static async Task<string> Read(StreamReader reader, CancellationTokenSource deadline, bool retain)
    {
        StringBuilder? result = retain ? new() : null;
        char[] buffer = new char[4096];
        int total = 0, read;
        while ((read = await reader.ReadAsync(buffer, deadline.Token)) != 0)
        {
            total += read;
            if (total > 1024 * 1024)
            {
                deadline.Cancel();
                break;
            }
            result?.Append(buffer, 0, read);
        }
        return result?.ToString() ?? "";
    }
}
