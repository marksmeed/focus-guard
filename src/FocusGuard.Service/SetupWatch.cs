using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using FocusGuard.Core;
using QRCoder;

namespace FocusGuard.Service;

/// <summary>
/// watch-setup [--language de] [--phone --pin -]: what the last pages of Setup show, from the service that was just started. Setup is one small
/// program without the parts to talk to the service or draw a QR code, so it starts this and reads a line at a time:
///   code TAB until TAB rows of 0 and 1 with / between them     a code for connecting a phone (with --phone)
///   problem TAB text                                           there is no code, and why
///   phone TAB name                                             a phone has just been connected
///   line TAB kind TAB title TAB text, ..., end                 what works now (see FirstLook), again each time it changes
/// It ends when Setup does, or after half an hour.
/// </summary>
internal static class SetupWatch
{
    private static readonly TimeSpan StartsWithin = TimeSpan.FromSeconds(60), Lifetime = TimeSpan.FromMinutes(30);

    public static int Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Words.Use(Array.IndexOf(args, "--language") is var l and >= 0 && l + 1 < args.Length ? args[l + 1] : "en");
        var phone = args.Contains("--phone");
        var pin = phone && Array.IndexOf(args, "--pin") is var i and >= 0 && i + 1 < args.Length && args[i + 1] == "-" ? CliCommands.ReadSecret() : null;
        if (phone && pin is null)
        {
            Console.Error.WriteLine("Usage: FocusGuard.Service.exe watch-setup [--phone --pin -], with the PIN on standard input");
            return 2;
        }
        // Setup keeps its end of the input open. When that closes, Setup has gone.
        var gone = new CancellationTokenSource(Lifetime);
        new Thread(() => { while (Console.In.ReadLine() is not null) { } gone.Cancel(); }) { IsBackground = true }.Start();
        try { RunAsync(pin, gone.Token).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        return 0;
    }

    private static async Task RunAsync(string? pin, CancellationToken ct)
    {
        var phone = pin is not null;
        var started = Environment.TickCount64;
        bool MayBeStarting() => Environment.TickCount64 - started < StartsWithin.TotalMilliseconds;
        DateTimeOffset? codeUntil = null;
        HashSet<string>? phones = null;
        var last = "";
        while (true)
        {
            if (await AskAsync(new IpcRequest { Command = IpcCommands.Status }, 5, ct) is { Status: { } status })
            {
                phones ??= status.Phones.Select(p => p.Id).ToHashSet();
                foreach (var added in status.Phones.Where(p => phones.Add(p.Id))) { Say("phone", added.Name); codeUntil = null; }
                var lines = string.Join("\n", FirstLook.For(status, DateTimeOffset.Now, TimeZoneInfo.Local).Select(l => Line("line", l.Kind, Words.Tr(l.Title), Words.Tr(l.Text))).Append("end"));
                if (lines != last) Console.WriteLine(last = lines);
                if (phone)
                {
                    // Once: a new code is only made when the parent asks for one, by starting this again.
                    var response = await AskAsync(new IpcRequest { Command = IpcCommands.PairPhone, Pin = pin }, 30, ct);
                    if (response?.PhoneOffer is { } offer)
                    {
                        phone = false;
                        codeUntil = offer.Expires;
                        Say("code", offer.Expires.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), Modules(offer.Link));
                    }
                    else if (!MayBeStarting() || response?.Error?.Contains("still starting", StringComparison.Ordinal) == false)
                    {
                        phone = false;
                        Problem(response?.Error ?? "FocusCollie didn’t answer. You can connect a phone later, in the Parent panel.");
                    }
                }
                if (codeUntil < DateTimeOffset.Now)
                {
                    codeUntil = null;
                    Problem("The code ran out. Press New code for another.");
                }
            }
            else if (phone && !MayBeStarting())
            {
                phone = false;
                Problem("FocusCollie didn’t answer. You can connect a phone later, in the Parent panel.");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private static void Problem(string why) => Say("problem", Words.Tr(why));

    private static void Say(params string[] parts) => Console.WriteLine(Line(parts));

    /// <summary>Names of phones and accounts can hold anything, so no part can start a new one.</summary>
    internal static string Line(params string[] parts) => string.Join('\t', parts.Select(p => new string(p.Select(c => char.IsControl(c) ? ' ' : c).ToArray())));

    /// <summary>The QR code's squares, without the white border it needs around it.</summary>
    internal static string Modules(string text)
    {
        const int border = 4;
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        return string.Join('/', rows.Skip(border).Take(rows.Count - 2 * border).Select(r => new string(Enumerable.Range(border, rows.Count - 2 * border).Select(x => r[x] ? '1' : '0').ToArray())));
    }

    /// <summary>One request to the running service. Null when it doesn't answer.</summary>
    private static async Task<IpcResponse?> AskAsync(IpcRequest request, int seconds, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(limit.Token);
            // The PIN only goes to the real FocusGuard, which runs as a Windows service.
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var process) || !ProcessIdToSessionId(process, out var session) || session != 0) return null;
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(Ipc.Serialize(request));
            return await reader.ReadLineAsync(limit.Token) is { } line ? Ipc.Deserialize<IpcResponse>(line) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.Text.Json.JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
}
