using System.IO.Pipes;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// The program as Firefox starts it, with the child's own rights: it passes the extension's questions to the service and ends
/// with Firefox (see <see cref="FirefoxLink"/>).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class FirefoxLinkProgram
{
    public static int Run()
    {
        using var from = Console.OpenStandardInput();
        using var to = Console.OpenStandardOutput();
        new FirefoxLink(SendAsync).RunAsync(from, to).GetAwaiter().GetResult();
        Environment.Exit(0); // A read from Firefox may still be waiting.
        return 0;
    }

    private static async Task<IpcResponse> SendAsync(IpcRequest request)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await pipe.ConnectAsync(limit.Token);
            // As in the tray: the service is in session 0, and anything else answering to this name isn't it.
            if (NativeMethods.GetPipeServerSession(pipe.SafePipeHandle) != 0) return IpcResponse.Fail("FocusCollie isn't running properly.");
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(Ipc.Serialize(request));
            return await reader.ReadLineAsync(limit.Token) is { } line && Ipc.Deserialize<IpcResponse>(line) is { } response ? response : IpcResponse.Fail("No reply from FocusCollie.");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            return IpcResponse.Fail("FocusCollie isn't running.");
        }
    }
}
