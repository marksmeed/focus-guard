using System.IO.Pipes;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>Sends one request to the FocusGuard service and waits for its reply.</summary>
internal static class PipeClient
{
    public static async Task<IpcResponse> SendAsync(IpcRequest request)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            // These two go out to focusguard.uk, so give them longer.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(request.Command is IpcCommands.RequestPinReset or IpcCommands.PairPhone ? 30 : 5));
            await pipe.ConnectAsync(cts.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(Ipc.Serialize(request));
            var line = await reader.ReadLineAsync(cts.Token);
            return (line is null ? null : Ipc.Deserialize<IpcResponse>(line)) ?? IpcResponse.Fail("No reply from FocusGuard.");
        }
        catch (Exception)
        {
            return IpcResponse.Fail("FocusGuard service is not running.");
        }
    }
}
