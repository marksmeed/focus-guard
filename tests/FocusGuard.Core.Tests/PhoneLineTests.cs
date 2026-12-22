using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PhoneLineTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly string _address;
    private readonly SemaphoreSlim _checks = new(0);
    private readonly SemaphoreSlim _saying = new(1);
    private readonly PhoneLine _line;

    public PhoneLineTests()
    {
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        _server.Prefixes.Add($"http://localhost:{port}/");
        _server.Start();
        _address = $"ws://localhost:{port}/listen";
        _line = new PhoneLine(() => _checks.Release(), TimeSpan.FromMilliseconds(200), TimeSpan.Zero, TimeSpan.FromMilliseconds(300));
    }

    public void Dispose()
    {
        _line.Dispose();
        _server.Close();
    }

    private async Task<WebSocket> AcceptAsync() =>
        (await (await _server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10))).AcceptWebSocketAsync(null)).WebSocket;

    private async Task CheckedAsync() => Assert.True(await _checks.WaitAsync(TimeSpan.FromSeconds(10)), "Wasn't told to check.");

    /// <summary>One at a time: on Windows, a "check" sent during a "pong" ends the connection.</summary>
    private async Task Say(WebSocket socket, string text)
    {
        await _saying.WaitAsync();
        try { await socket.SendAsync(Encoding.ASCII.GetBytes(text), WebSocketMessageType.Text, true, default); }
        finally { _saying.Release(); }
    }

    /// <summary>Answers pings, as the Worker does.</summary>
    private async Task AnswerAsync(WebSocket socket)
    {
        var buffer = new byte[64];
        try
        {
            while ((await socket.ReceiveAsync(buffer, default)).MessageType != WebSocketMessageType.Close) await Say(socket, "pong");
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or HttpListenerException) { }
    }

    [Fact]
    public async Task Checks_once_open_and_whenever_told()
    {
        _line.Use(_address);
        var server = await AcceptAsync();
        _ = AnswerAsync(server);
        await CheckedAsync();
        Assert.True(_line.IsOpen);

        await Task.Delay(1000); // Longer than it waits for an answer, so the pings and pongs are working.
        Assert.True(_line.IsOpen);
        Assert.Equal(0, _checks.CurrentCount); // A pong isn't news.

        await Say(server, "check");
        await CheckedAsync();
    }

    [Fact]
    public async Task Notices_a_line_that_has_gone_dead()
    {
        _line.Use(_address);
        await AcceptAsync(); // Never answers.
        await CheckedAsync();
        await CheckedAsync(); // Collects what it may have missed.
        Assert.False(_line.IsOpen);
    }

    [Fact]
    public async Task Opens_again_after_the_other_end_closes()
    {
        _line.Use(_address);
        var server = await AcceptAsync();
        _ = AnswerAsync(server);
        await CheckedAsync();
        await Task.Delay(500);
        await server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default).WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
        await CheckedAsync();
        Assert.False(_line.IsOpen);

        _line.Use(_address);
        _ = AnswerAsync(await AcceptAsync());
        await CheckedAsync();
        Assert.True(_line.IsOpen);
    }

    [Fact]
    public async Task A_line_that_drops_at_once_is_not_tried_again_straight_away()
    {
        _line.Use(_address);
        await (await AcceptAsync()).CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);
        await CheckedAsync();
        await CheckedAsync();
        var next = _server.GetContextAsync();
        _line.Use(_address);
        await Task.Delay(500);
        Assert.False(next.IsCompleted);
    }

    [Fact]
    public async Task Closing_it_is_quiet()
    {
        _line.Use(_address);
        _ = AnswerAsync(await AcceptAsync());
        await CheckedAsync();
        _line.Close();
        Assert.False(_line.IsOpen);
        Assert.False(await _checks.WaitAsync(500));
    }

    [Theory]
    [InlineData("ws://example.com/listen")]
    [InlineData("https://example.com/listen")]
    [InlineData("nonsense")]
    public void Only_opens_encrypted_lines(string address)
    {
        _line.Use(address);
        Assert.False(_line.IsOpen);
    }
}
