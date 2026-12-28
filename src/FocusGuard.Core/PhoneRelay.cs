using System.Net.Http.Json;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>A refusal from the relay. <see cref="Code"/> is its short reason, e.g. "unknown" or "gone".</summary>
public sealed class RelayException : Exception
{
    public RelayException(string code) : base($"The relay answered '{code}'.") => Code = code;
    public string Code { get; }
}

public sealed record RelayMessage(long Id, string Phone, string Kind, string Body);

/// <param name="Time">The relay's clock, in milliseconds.</param>
/// <param name="Next">Seconds until the PC should ask again.</param>
/// <param name="Watching">Phones that have the app open.</param>
/// <param name="Phones">Every phone the relay knows for this PC.</param>
/// <param name="Line">Where to open a <see cref="PhoneLine"/>, when the relay has that and this PC hasn't got one open.</param>
public sealed record RelayPoll(long Time, int Next, List<RelayMessage> Messages, List<string> Watching, List<string> Phones, string? Line = null);

/// <summary>Talks to server/api/relay.php. Everything passed through is already sealed.</summary>
public sealed class PhoneRelay
{
    public const string DefaultUrl = "https://focusguard.uk/api/relay.php";
    public const string DefaultAppUrl = "https://focusguard.uk/app/";

    private readonly HttpClient _http;
    private readonly string _url;

    public PhoneRelay(HttpClient http, string url = DefaultUrl)
    {
        _http = http;
        _url = url;
    }

    /// <param name="phones">Phones to put back if the relay has lost this PC, with the hashes of their tokens.</param>
    public Task RegisterAsync(string pc, string token, IEnumerable<PairedPhone> phones, CancellationToken ct) =>
        CallAsync(new { op = "pc.register", pc, token, phones = phones.Select(p => new { id = p.Id, token = p.TokenHash }).ToList() }, ct);

    public Task OfferAsync(string pc, string token, string pair, CancellationToken ct) => CallAsync(new { op = "pc.offer", pc, token, pair }, ct);

    /// <param name="ack">Messages already dealt with, which the relay can delete.</param>
    /// <param name="line">True while a <see cref="PhoneLine"/> is open, so the PC needn't ask as often.</param>
    /// <param name="asleep">True when the PC has said goodbye and hasn't woken, so that asking doesn't take the goodbye back.</param>
    public async Task<RelayPoll> PollAsync(string pc, string token, IReadOnlyCollection<long> ack, bool line, bool asleep, CancellationToken ct) =>
        (await CallAsync(new { op = "pc.poll", pc, token, ack, line, asleep }, ct)).Deserialize<RelayPoll>(PhoneSnapshots.Json) ?? throw new RelayException("empty");

    public Task PutAsync(string pc, string token, string phone, string slot, string body, CancellationToken ct) =>
        CallAsync(new { op = "pc.put", pc, token, phone, slot, body }, ct);

    public Task RemoveAsync(string pc, string token, string phone, CancellationToken ct) => CallAsync(new { op = "pc.remove", pc, token, phone }, ct);

    /// <summary>Passes on an encrypted alert. Throws "gone" when the phone has stopped taking alerts.</summary>
    public Task PushAsync(string pc, string token, string endpoint, string body, CancellationToken ct) =>
        CallAsync(new { op = "pc.push", pc, token, endpoint, body }, ct);

    /// <summary>Leaves an encrypted alert to send this phone if the PC goes quiet. A null endpoint takes it away.</summary>
    public Task AlarmAsync(string pc, string token, string phone, string? endpoint, string? body, CancellationToken ct) =>
        CallAsync(new { op = "pc.alarm", pc, token, phone, endpoint, body }, ct);

    /// <summary>The same for a PC that said goodbye and then isn't heard from for two days. Throws "bad op" at a relay from before this.</summary>
    public Task AwayAsync(string pc, string token, string phone, string? endpoint, string? body, CancellationToken ct) =>
        CallAsync(new { op = "pc.away", pc, token, phone, endpoint, body }, ct);

    /// <summary>Says that the PC is about to go quiet, so nobody is alerted about it.</summary>
    public Task ByeAsync(string pc, string token, CancellationToken ct) => CallAsync(new { op = "pc.bye", pc, token }, ct);

    private async Task<JsonElement> CallAsync(object request, CancellationToken ct)
    {
        using var reply = await _http.PostAsJsonAsync(_url, request, PhoneSnapshots.Json, ct);
        JsonElement json;
        try { json = await reply.Content.ReadFromJsonAsync<JsonElement>(PhoneSnapshots.Json, ct); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new RelayException($"http {(int)reply.StatusCode}");
        }
        if (json.ValueKind != JsonValueKind.Object) throw new RelayException($"http {(int)reply.StatusCode}");
        if (json.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return json;
        throw new RelayException(json.TryGetProperty("error", out var e) ? e.ToString() : $"http {(int)reply.StatusCode}");
    }
}
