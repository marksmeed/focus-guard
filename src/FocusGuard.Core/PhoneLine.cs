using System.Net.WebSockets;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// One connection the PC keeps open so that it can be told "check now" (see cloudflare/worker.js and docs/phone-link.md).
/// Nothing else comes down it: messages are still collected from the relay. When it can't be opened, the PC just asks
/// the relay more often.
/// </summary>
public sealed class PhoneLine : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxBackOff = TimeSpan.FromMinutes(10);

    private readonly Action _check;
    private readonly TimeSpan _pingEvery;
    private readonly TimeSpan _spread;
    private readonly TimeSpan _steady;
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private volatile bool _open;
    private int _failures;
    private long _notBefore;

    /// <param name="check">Called, from any thread, when the PC should ask the relay now.</param>
    /// <param name="pingEvery">How often to make sure the line still works.</param>
    /// <param name="spread">After losing the line, wait up to this long, so that thousands of PCs don't all ask at once.</param>
    /// <param name="steady">A line that doesn't last this long counts as a failure, and is tried less and less often.</param>
    public PhoneLine(Action check, TimeSpan? pingEvery = null, TimeSpan? spread = null, TimeSpan? steady = null)
    {
        _check = check;
        _pingEvery = pingEvery ?? TimeSpan.FromSeconds(50);
        _spread = spread ?? TimeSpan.FromSeconds(20);
        _steady = steady ?? TimeSpan.FromMinutes(2);
    }

    public bool IsOpen => _open;

    /// <summary>Opens the line at an address from the relay, unless one is open or being opened, or it failed a moment ago.</summary>
    public void Use(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !(uri.Scheme == "wss" || (uri.Scheme == "ws" && uri.IsLoopback))) return;
        lock (_gate)
        {
            if (_current is not null || Environment.TickCount64 < _notBefore) return;
            var mine = _current = new CancellationTokenSource();
            _ = Task.Run(() => HoldAsync(uri, mine));
        }
    }

    /// <summary>Drops the line, e.g. when no phone is connected any more or the PC has just woken up.</summary>
    public void Close()
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            _open = false;
            current = _current;
            _current = null;
        }
        // Let go of first, so that its end isn't taken for a lost line.
        try { current?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose() => Close();

    private async Task HoldAsync(Uri uri, CancellationTokenSource mine)
    {
        var ct = mine.Token;
        var opened = false;
        var openedAt = 0L;
        using var socket = new ClientWebSocket();
        try
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(ConnectTimeout);
                await socket.ConnectAsync(uri, limit.Token);
            }
            lock (_gate)
            {
                if (_current != mine) return;
                _open = opened = true;
                openedAt = Environment.TickCount64;
            }
            _check(); // Something may have arrived while the line was being opened.
            await ListenAsync(socket, ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or HttpRequestException or InvalidOperationException)
        {
            // The relay is asked more often until the line is back.
        }
        finally
        {
            bool lost;
            lock (_gate)
            {
                lost = _current == mine;
                if (lost)
                {
                    _open = false;
                    _current = null;
                    if (opened && Environment.TickCount64 - openedAt >= _steady.TotalMilliseconds) _failures = 0;
                    else
                    {
                        var wait = Math.Min(MaxBackOff.TotalMilliseconds, 15_000 * Math.Pow(2, Math.Min(_failures++, 10)));
                        _notBefore = Environment.TickCount64 + (long)(wait * (0.5 + Random.Shared.NextDouble() / 2));
                    }
                }
            }
            if (lost && opened)
            {
                await Task.Delay(_spread * Random.Shared.NextDouble(), CancellationToken.None);
                _check(); // Collects anything missed, and a new address.
            }
            mine.Dispose();
        }
    }

    private async Task ListenAsync(ClientWebSocket socket, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A connection can be cut without either end hearing of it, so it has to answer now and then.
        quiet.CancelAfter(_pingEvery * 2);
        var pinging = PingAsync(socket, quiet.Token);
        var buffer = new byte[256];
        try
        {
            while (true)
            {
                var got = await socket.ReceiveAsync(buffer, quiet.Token);
                if (got.MessageType == WebSocketMessageType.Close) return;
                quiet.CancelAfter(_pingEvery * 2);
                if (Encoding.ASCII.GetString(buffer, 0, got.Count) == "check") _check();
            }
        }
        finally
        {
            quiet.Cancel();
            await pinging;
        }
    }

    private async Task PingAsync(ClientWebSocket socket, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_pingEvery, ct);
                await socket.SendAsync("ping"u8.ToArray(), WebSocketMessageType.Text, true, ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // The listener notices that the line has gone.
        }
    }
}
