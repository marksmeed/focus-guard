using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// The other half of the browsers' script (<see cref="SiteLists.Script"/>): it hands out the script, and takes the
/// connections to sites that may be on a ready-made list. An allowed site is passed straight through, still encrypted
/// between the browser and the site; a blocked one is refused. It only answers programs on this PC.
/// </summary>
public sealed class SiteChecker : IDisposable
{
    private const int MaxHeader = 64 * 1024;
    private static readonly TimeSpan HeaderTime = TimeSpan.FromSeconds(15);
    /// <summary>How long a connection may go on once its site is no longer allowed: longer than the closing countdown.</summary>
    private static readonly TimeSpan CutAfter = TimeSpan.FromMinutes(2);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, Decision?> _check;
    private readonly Func<int, string?> _script;
    private readonly string _path;

    /// <param name="check">Whether a site is allowed now, or null when the script had no reason to send it here.</param>
    /// <param name="script">The script to hand out, given this checker's port.</param>
    public SiteChecker(Func<string, Decision?> check, Func<int, string?> script)
    {
        _check = check;
        _script = script;
        _path = "/" + Guid.NewGuid().ToString("N")[..12];
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Where the browsers get the script. The version makes them fetch it again when the lists or rules change.</summary>
    public string ScriptUrl(string version) => $"http://127.0.0.1:{Port}{_path}/{version}.pac";

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
            catch (SocketException) { await Task.Delay(100); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var headerTime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                headerTime.CancelAfter(HeaderTime);
                if (await ReadHeaderAsync(stream, headerTime.Token) is not var (header, rest)) return;
                var lines = header.Split("\r\n");
                var request = lines[0].Split(' ');
                if (request.Length != 3) return;

                if (request[0] == "GET" && request[1].StartsWith(_path + "/", StringComparison.Ordinal))
                {
                    var script = _script(Port);
                    await ReplyAsync(stream, script is null ? "404 Not Found" : "200 OK", "application/x-ns-proxy-autoconfig", script ?? "");
                    return;
                }
                var secure = request[0] == "CONNECT";
                if (!Uri.TryCreate(secure ? "https://" + request[1] : request[1], UriKind.Absolute, out var target) ||
                    (!secure && target.Scheme != "http") || _check(target.IdnHost.TrimEnd('.')) is not { } decision)
                {
                    await ReplyAsync(stream, "400 Bad Request", "text/plain", "");
                    return;
                }
                if (!decision.Allowed)
                {
                    await ReplyAsync(stream, "403 Forbidden", "text/html; charset=utf-8", BlockedPage(target.IdnHost, decision.Reason));
                    return;
                }
                await PassOnAsync(stream, target, secure, lines, rest);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Either end went away.
            }
        }
    }

    private async Task PassOnAsync(NetworkStream browser, Uri target, bool secure, string[] lines, byte[] rest)
    {
        using var site = new TcpClient();
        try
        {
            using var connectTime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            connectTime.CancelAfter(TimeSpan.FromSeconds(20));
            // This runs with more rights than the person at the PC, so it never reaches this PC's own services for them.
            var addresses = (await Dns.GetHostAddressesAsync(target.IdnHost, connectTime.Token)).Where(a => !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any)).ToArray();
            if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            await ConnectAsync(site, addresses, target.Port, connectTime.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            await ReplyAsync(browser, "502 Bad Gateway", "text/plain", "This website can't be reached.");
            return;
        }
        site.NoDelay = true;
        var stream = site.GetStream();
        if (secure)
        {
            await browser.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), _stop.Token);
        }
        else
        {
            // One request to a connection, so the next one is checked as well. A page's own connection (WebSocket) keeps its headers.
            var upgrade = lines.Any(l => l.StartsWith("Upgrade:", StringComparison.OrdinalIgnoreCase));
            var kept = lines.Skip(1).Where(l => l.Length > 0 && !l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) &&
                (upgrade || !l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)));
            var header = $"{lines[0].Split(' ')[0]} {target.PathAndQuery} HTTP/1.1\r\n" + string.Concat(kept.Select(l => l + "\r\n")) +
                (upgrade ? "\r\n" : "Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.Latin1.GetBytes(header), _stop.Token);
        }
        if (rest.Length > 0) await stream.WriteAsync(rest, _stop.Token);

        using var done = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var up = CopyAsync(browser, stream, site, done.Token);
        var down = CopyAsync(stream, browser, null, done.Token);
        var cut = CutWhenBlockedAsync(target.IdnHost, done.Token);
        // The site finishing ends it. The browser finishing first doesn't: the answer may still be on its way.
        await Task.WhenAny(down, cut, Task.WhenAll(up, down));
        done.Cancel();
    }

    private static async Task ConnectAsync(TcpClient site, IPAddress[] addresses, int port, CancellationToken ct)
    {
        // One address at a time, the older kind first: many homes have no working IPv6.
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            using var turn = CancellationTokenSource.CreateLinkedTokenSource(ct);
            turn.CancelAfter(TimeSpan.FromSeconds(6));
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), turn.Token);
                site.Client = socket;
                return;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                ct.ThrowIfCancellationRequested();
            }
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, TcpClient? finish, CancellationToken ct)
    {
        try
        {
            await from.CopyToAsync(to, 64 * 1024, ct);
            finish?.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Finished or cut.
        }
    }

    private async Task CutWhenBlockedAsync(string host, CancellationToken ct)
    {
        var blocked = TimeSpan.Zero;
        var step = TimeSpan.FromSeconds(10);
        try
        {
            while (blocked < CutAfter)
            {
                await Task.Delay(step, ct);
                blocked = _check(host) is { Allowed: false } ? blocked + step : TimeSpan.Zero;
            }
        }
        catch (OperationCanceledException)
        {
            // The connection ended by itself.
        }
    }

    private static async Task<(string Header, byte[] After)?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeader];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) return null;
            var from = Math.Max(0, length - 3);
            length += read;
            var end = buffer.AsSpan(from, length - from).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return (Encoding.Latin1.GetString(buffer, 0, from + end), buffer[(from + end + 4)..length]);
        }
        return null;
    }

    private static async Task ReplyAsync(NetworkStream stream, string status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(bytes);
    }

    /// <summary>For the few sites without encryption. The title is the site's name, the same as the browser's own blocked page.</summary>
    private static string BlockedPage(string host, string reason) => $$"""
        <!doctype html><html lang="en"><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(host)}}</title>
        <style>body{font:16px/1.5 "Segoe UI",sans-serif;color:#1f2937;max-width:32rem;margin:18vh auto;padding:0 1rem}h1{font-size:1.5rem}</style>
        <h1>{{WebUtility.HtmlEncode(host)}} is blocked</h1><p>{{WebUtility.HtmlEncode(reason)}}. To ask for it, use the FocusGuard message by the clock.</p></html>
        """;

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
