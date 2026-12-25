using System.Net;
using System.Net.Sockets;
using System.Text;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks at the front page of an open website that is on no list, to see whether it says that it is for adults only
/// (<see cref="PageLook"/>). The website gets one more visit, from this PC. Nobody else is told anything.
/// </summary>
public sealed class SiteLookService : BackgroundService
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1), PageTime = TimeSpan.FromSeconds(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<SiteLookService> _log;
    private readonly HttpClient _http;

    public SiteLookService(LimiterRuntime runtime, ILogger<SiteLookService> log)
    {
        _runtime = runtime;
        _log = log;
        _http = new HttpClient(new SocketsHttpHandler
        {
            // A website mustn't be able to use this to reach the home network, also not by sending it on to another address.
            ConnectCallback = ConnectAsync, UseProxy = false, UseCookies = false, MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        }) { Timeout = PageTime };
        // Without FocusGuard's name: a website shouldn't learn from this that a family uses it.
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-GB,en;q=0.8");
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(SiteChecker.IsOnTheInternet).ToArray();
        if (addresses.Length == 0) throw new HttpRequestException("Not on the internet.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(LookEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                // Several at a time, so a slow website doesn't hold up the others.
                var sites = new List<string>();
                while (sites.Count < 5 && _runtime.NextToLookAt() is { } site) sites.Add(site);
                await Task.WhenAll(sites.Select(s => LookAsync(s, stoppingToken)));
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            _http.Dispose();
        }
    }

    private async Task LookAsync(string site, CancellationToken ct)
    {
        // A plain address needs no visit.
        if (PageLook.Judge(site, null, null) is { } plain)
        {
            _runtime.NoteLook(site, plain);
            return;
        }
        try
        {
            using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
            time.CancelAfter(PageTime);
            var (rating, html) = await FrontPageAsync(site, time.Token);
            _runtime.NoteLook(site, PageLook.Judge(site, rating, html));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException or InvalidOperationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _log.LogDebug("Could not look at a website's front page: {Message}", ex.Message);
            _runtime.CouldNotLookAt(site);
        }
    }

    private async Task<(string? Rating, string Html)> FrontPageAsync(string site, CancellationToken ct)
    {
        using var reply = await GetAsync($"https://{site}/", ct) ?? await GetAsync($"https://www.{site}/", ct) ?? throw new HttpRequestException("No answer.");
        var rating = reply.Headers.TryGetValues("Rating", out var values) ? string.Join(",", values) : null;
        if (reply.Content.Headers.ContentType?.MediaType is { } type && !type.Contains("html", StringComparison.OrdinalIgnoreCase)) return (rating, "");
        await using var body = await reply.Content.ReadAsStreamAsync(ct);
        var page = new byte[PageLook.MostRead];
        var read = await body.ReadAtLeastAsync(page, page.Length, throwOnEndOfStream: false, ct);
        // The label is plain English letters, which are the same in every way of writing them that websites use.
        return (rating, Encoding.Latin1.GetString(page, 0, read));
    }

    /// <summary>The page, also when the website answers with an error: the label is often on those too. Null when it can't be reached.</summary>
    private async Task<HttpResponseMessage?> GetAsync(string address, CancellationToken ct)
    {
        try { return await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException) { return null; }
    }
}
