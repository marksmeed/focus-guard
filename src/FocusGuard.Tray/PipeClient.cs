using System.IO.Pipes;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>Sends one request to the FocusGuard service and waits for its reply.</summary>
internal static class PipeClient
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    private static bool ServerIsService(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) return true; // can't tell: don't break the tray
        if (!ProcessIdToSessionId(pid, out var session)) return true;
        return session == 0;
    }

    public static async Task<IpcResponse> SendAsync(IpcRequest request)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            // These go out to focusguard.uk, or read many files, so give them longer.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(request.Command switch
            {
                IpcCommands.MakeReport or IpcCommands.CheckPrograms or IpcCommands.SetEnabled or IpcCommands.SetDefaultGroup or
                    IpcCommands.EndLearning or IpcCommands.WhatWeFound or IpcCommands.AcceptFound or IpcCommands.MakeFeedback or IpcCommands.UninstallEnded => 120,
                IpcCommands.RequestPinReset or IpcCommands.PairPhone or IpcCommands.SendReport => 30,
                IpcCommands.PreviewSite => 40,
                _ => 5,
            }));
            await pipe.ConnectAsync(cts.Token);
            // The real FocusGuard runs as a Windows service, in session 0. Anything else answering on this name is an
            // impostor, so don't send it anything (it could be collecting the PIN).
            if (!ServerIsService(pipe)) return IpcResponse.Fail("FocusCollie isn't running properly. Restart the PC.");
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(Ipc.Serialize(request));
            var line = await reader.ReadLineAsync(cts.Token);
            return (line is null ? null : Ipc.Deserialize<IpcResponse>(line)) ?? IpcResponse.Fail("No reply from FocusCollie.");
        }
        catch (Exception)
        {
            return IpcResponse.Fail("FocusCollie service is not running.");
        }
    }
}
