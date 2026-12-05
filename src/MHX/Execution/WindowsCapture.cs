using System.IO.Pipes;

namespace MHX.Execution;

internal static class WindowsCapture
{
    public static string SdkList(LaunchPlan plan)
    {
        using AnonymousPipeServerStream input = new(PipeDirection.Out, HandleInheritability.Inheritable);
        using AnonymousPipeServerStream output = new(PipeDirection.In, HandleInheritability.Inheritable);
        using AnonymousPipeServerStream error = new(PipeDirection.In, HandleInheritability.Inheritable);
        using CancellationTokenSource timeout = new(SdkCapture.Deadline);
        WindowsProcess.StandardHandles handles = new(input.ClientSafePipeHandle.DangerousGetHandle(),
            output.ClientSafePipeHandle.DangerousGetHandle(), error.ClientSafePipeHandle.DangerousGetHandle());
        int released = 0;
        void ReleaseParentCopies()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            input.Dispose();
        }
        Task<int> process = Task.Run(() =>
        {
            try
            {
                return WindowsProcess.Run(plan, handles, ReleaseParentCopies, timeout.Token);
            }
            catch
            {
                timeout.Cancel();
                throw;
            }
            finally { ReleaseParentCopies(); }
        });
        using StreamReader stdout = new(output, leaveOpen: true), stderr = new(error, leaveOpen: true);
        Task<string> text = SdkCapture.Read(stdout, timeout, retain: true);
        Task<string> diagnostic = SdkCapture.Read(stderr, timeout, retain: false);
        try
        {
            int exit = process.GetAwaiter().GetResult();
            Task.WhenAll(text, diagnostic).GetAwaiter().GetResult();
            timeout.Token.ThrowIfCancellationRequested();
            if (exit != 0) throw new MhxException(".NET SDK discovery failed.");
            return text.Result;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { throw new MhxException(SdkCapture.LimitError); }
        finally
        {
            timeout.Cancel();
            // Observe reader cancellation/failures before disposing their streams.
            try { Task.WhenAll(text, diagnostic).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }
}
