using System.Security.Cryptography;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>What the phone link needs from the rest of FocusGuard.</summary>
public interface IPhoneHost
{
    string PcName { get; }
    LimiterConfig Config { get; }
    StatusInfo Status(DateTimeOffset now);
    List<ActivityEntry> Activity(DateTimeOffset now);
    /// <summary>Runs a parent command that came from a paired phone, so it needs no PIN.</summary>
    IpcResponse Execute(IpcRequest request, string phoneName);
    PhoneLinkData LoadLink();
    void SaveLink(PhoneLinkData data);
    void Log(string message, Exception? error = null);
}

/// <param name="Link">The text for the QR code.</param>
public sealed record PhoneOffer(string Link, DateTimeOffset Expires);

/// <summary>
/// The PC's end of the phone link (see docs/phone-link.md): pairs phones, runs their commands, sends them snapshots of
/// what's going on, and alerts them when the child asks for time. Nothing is sent until a parent connects a phone.
/// </summary>
public sealed class PhoneLink
{
    public static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(15);
    public const int MaxPhones = 10;
    private const int MaxOffers = 4;
    private const int KeepResults = 10;
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AlertWindow = TimeSpan.FromMinutes(30);

    private sealed record Offer(string PairId, byte[] Secret, ECDiffieHellman Key, DateTimeOffset Expires);

    /// <summary>What a phone was last sent, kept in memory only.</summary>
    private sealed class PhoneView
    {
        public readonly Dictionary<string, string> Sent = new();
        public readonly List<PhoneResult> Results = new();
        public readonly HashSet<string> Alerted = new();
    }

    private readonly IPhoneHost _host;
    private readonly PhoneRelay _relay;
    private readonly string _appUrl;
    private readonly object _gate = new();
    private readonly List<Offer> _offers = new();
    private readonly Dictionary<string, PhoneView> _views = new();
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private PhoneLinkData _data;
    private readonly HashSet<long> _done = new();
    private long _version;

    public PhoneLink(IPhoneHost host, PhoneRelay relay, string appUrl = PhoneRelay.DefaultAppUrl)
    {
        _host = host;
        _relay = relay;
        _appUrl = appUrl;
        _data = host.LoadLink();
    }

    public List<PhoneSummary> Phones
    {
        get { lock (_gate) return _data.Phones.Select(p => new PhoneSummary(p.Id, p.Name, p.PairedAt, p.Push is not null)).ToList(); }
    }

    /// <summary>True when there is a reason to contact the relay.</summary>
    public bool Active
    {
        get
        {
            lock (_gate)
            {
                DropOldOffers();
                return _data.PcId is not null && (_data.Phones.Count > 0 || _data.Removed.Count > 0 || _offers.Count > 0);
            }
        }
    }

    /// <summary>Makes a code for connecting one phone. It works once, for 15 minutes.</summary>
    public async Task<PhoneOffer> CreateOfferAsync(CancellationToken ct)
    {
        string pc, token;
        lock (_gate)
        {
            if (_data.Phones.Count >= MaxPhones) throw new InvalidOperationException($"{MaxPhones} phones are already connected. Remove one first.");
            if (_data.PcId is null) Save(_data with { PcId = PhoneCrypto.RandomId(), PcToken = PhoneCrypto.RandomId(32) });
            (pc, token) = (_data.PcId!, _data.PcToken!);
        }
        await _relay.RegisterAsync(pc, token, ct);

        var secret = RandomNumberGenerator.GetBytes(16);
        var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var offer = new Offer(PhoneCrypto.PairId(secret), secret, key, DateTimeOffset.Now + OfferLifetime);
        await _relay.OfferAsync(pc, token, offer.PairId, ct);
        lock (_gate)
        {
            DropOldOffers();
            while (_offers.Count >= MaxOffers) DropOffer(_offers[0]);
            _offers.Add(offer);
        }
        return new PhoneOffer($"{_appUrl}#1.{pc}.{PhoneCrypto.Encode(secret)}.{PhoneCrypto.Encode(PhoneCrypto.PublicBytes(key))}", offer.Expires);
    }

    /// <summary>Forgets a phone and its keys straight away; the relay is told at the next step.</summary>
    public bool Remove(string phoneId)
    {
        lock (_gate)
        {
            if (_data.Phones.All(p => p.Id != phoneId)) return false;
            Save(_data with { Phones = _data.Phones.Where(p => p.Id != phoneId).ToList(), Removed = _data.Removed.Append(phoneId).ToList() });
            _views.Remove(phoneId);
            return true;
        }
    }

    /// <summary>One round with the relay: collect messages, run them, then send alerts and changes. Returns the wait before the next.</summary>
    public async Task<TimeSpan> StepAsync(CancellationToken ct)
    {
        string pc, token;
        List<string> removed;
        lock (_gate)
        {
            if (_data.PcId is null || _data.PcToken is null) return TimeSpan.FromMinutes(1);
            (pc, token, removed) = (_data.PcId, _data.PcToken, _data.Removed);
        }

        RelayPoll poll;
        try
        {
            foreach (var id in removed)
            {
                await _relay.RemoveAsync(pc, token, id, ct);
                lock (_gate) Save(_data with { Removed = _data.Removed.Where(r => r != id).ToList() });
            }
            poll = await _relay.PollAsync(pc, token, _done, ct);
        }
        catch (RelayException ex) when (ex.Code == "unknown")
        {
            // The relay has lost this PC (e.g. its database was reset). Its phones can't connect any more, so start again.
            _host.Log("The relay no longer knows this PC; registering again");
            await _relay.RegisterAsync(pc, token, ct);
            poll = await _relay.PollAsync(pc, token, Array.Empty<long>(), ct);
        }

        _done.Clear();
        foreach (var message in poll.Messages)
        {
            await HandleAsync(pc, token, message, poll.Time, ct);
            _done.Add(message.Id);
        }
        ForgetMissing(poll.Phones);

        var now = DateTimeOffset.Now;
        var phones = PhonesNow();
        if (phones.Count > 0)
        {
            var status = _host.Status(now);
            await SendAlertsAsync(pc, token, phones, status, now, ct);
            foreach (var phone in PhonesNow())
            {
                var watching = poll.Watching.Contains(phone.Id) || poll.Messages.Any(m => m.Phone == phone.Id);
                await SendSnapshotsAsync(pc, token, phone, status, watching, poll.Time, now, ct);
            }
        }
        return TimeSpan.FromSeconds(Math.Clamp(poll.Next, 1, 300));
    }

    private List<PairedPhone> PhonesNow()
    {
        lock (_gate) return _data.Phones.ToList();
    }

    // ---------- Messages from phones ----------

    private async Task HandleAsync(string pc, string token, RelayMessage message, long relayTime, CancellationToken ct)
    {
        try
        {
            if (message.Kind == "pair") Pair(pc, message);
            else await RunCommandAsync(pc, message, relayTime, ct);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            // Not from a phone that has the right key: ignore it. A failed pairing is also removed from the relay.
            _host.Log("Ignored a phone message that couldn't be opened", ex);
            if (message.Kind == "pair") await _relay.RemoveAsync(pc, token, message.Phone, ct);
        }
    }

    private sealed record PairBody(string Pub, string? Name);

    private void Pair(string pc, RelayMessage message)
    {
        lock (_gate)
        {
            DropOldOffers();
            if (_data.Phones.Any(p => p.Id == message.Phone)) return; // delivered twice
            if (_data.Phones.Count >= MaxPhones) throw new CryptographicException("Too many phones.");
            foreach (var offer in _offers.ToList())
            {
                byte[] plain;
                try { plain = PhoneCrypto.Open(PhoneCrypto.PairKey(offer.Secret), $"pair|{pc}|{message.Phone}", message.Body); }
                catch (CryptographicException) { continue; }

                var body = JsonSerializer.Deserialize<PairBody>(plain, PhoneSnapshots.Json) ?? throw new JsonException("Empty pairing.");
                var (up, down) = PhoneCrypto.LinkKeys(offer.Key, PhoneCrypto.Decode(body.Pub), offer.Secret, pc, message.Phone);
                var phone = new PairedPhone
                {
                    Id = message.Phone, Name = CleanName(body.Name), PairedAt = DateTimeOffset.Now,
                    UpKey = PhoneCrypto.Encode(up), DownKey = PhoneCrypto.Encode(down),
                };
                DropOffer(offer);
                Save(_data with { Phones = _data.Phones.Append(phone).ToList() });
                _host.Log($"Phone connected: {phone.Name}");
                return;
            }
            throw new CryptographicException("No code matches this phone.");
        }
    }

    private static string CleanName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        return clean.Length > 0 ? clean : "Phone";
    }

    private async Task RunCommandAsync(string pc, RelayMessage message, long relayTime, CancellationToken ct)
    {
        PairedPhone phone;
        PhoneCommand command;
        lock (_gate)
        {
            phone = _data.Phones.FirstOrDefault(p => p.Id == message.Phone) ?? throw new CryptographicException("Unknown phone.");
            var plain = PhoneCrypto.Open(PhoneCrypto.Decode(phone.UpKey), $"up|{pc}|{phone.Id}", message.Body);
            command = JsonSerializer.Deserialize<PhoneCommand>(plain, PhoneSnapshots.Json) ?? throw new JsonException("Empty command.");
            if (command.N <= phone.LastNumber) return; // Already run: a repeat.
            if (Math.Abs(relayTime - command.N) > MaxAge.TotalMilliseconds)
            {
                // The number isn't saved, so a phone whose clock was wrong works again once it is put right.
                AddResult(phone.Id, new PhoneResult(command.Id, false, "That took too long to arrive, or the phone's clock is wrong. Try again."));
                return;
            }
            Update(phone.Id, p => p with { LastNumber = command.N });
        }

        PhoneResult result;
        try { result = await ExecuteAsync(phone, command, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _host.Log($"A command from {phone.Name} failed", ex);
            result = new PhoneResult(command.Id, false, "That didn't work. Try again.");
        }
        AddResult(phone.Id, result);
    }

    private async Task<PhoneResult> ExecuteAsync(PairedPhone phone, PhoneCommand c, CancellationToken ct)
    {
        switch (c.Do)
        {
            case "setPush":
                Update(phone.Id, p => p with { Push = c.Push });
                return new PhoneResult(c.Id, true);

            case "invite":
                try { return new PhoneResult(c.Id, true, Link: (await CreateOfferAsync(ct)).Link); }
                catch (InvalidOperationException ex) { return new PhoneResult(c.Id, false, ex.Message); }

            case "removePhone":
                return c.Phone is not null && Remove(c.Phone) ? new PhoneResult(c.Id, true) : new PhoneResult(c.Id, false, "That phone isn't connected any more.");

            case IpcCommands.SetAppGroup:
                var app = _host.Status(DateTimeOffset.Now).SeenApps.FirstOrDefault(a => PhoneSnapshots.AppId(a.Path) == c.App);
                if (app is null) return new PhoneResult(c.Id, false, "That app isn't on the PC's list any more.");
                return Run(phone, c, new IpcRequest { Command = c.Do, ExePath = app.Path, Group = c.Group, GroupId = c.GroupId });

            case IpcCommands.StartOverride:
            case IpcCommands.ClearOverrides:
            case IpcCommands.DeclineRequest:
            case IpcCommands.SetEnabled:
            case IpcCommands.SetDefaultGroup:
            case IpcCommands.SetPin:
                return Run(phone, c, new IpcRequest
                {
                    Command = c.Do, Kind = c.Kind, RuleId = c.Rule, Minutes = c.Minutes, Enabled = c.On, Group = c.Group, NewPin = c.NewPin,
                });

            default:
                return new PhoneResult(c.Id, false, "This PC's FocusGuard is too old for that. Update it and try again.");
        }
    }

    private PhoneResult Run(PairedPhone phone, PhoneCommand c, IpcRequest request)
    {
        var response = _host.Execute(request, phone.Name);
        return new PhoneResult(c.Id, response.Ok, response.Error);
    }

    // ---------- Messages to phones ----------

    private async Task SendSnapshotsAsync(string pc, string token, PairedPhone phone, StatusInfo status, bool watching, long relayTime, DateTimeOffset now, CancellationToken ct)
    {
        PhoneView view;
        List<PhoneResult> results;
        lock (_gate)
        {
            view = ViewOf(phone.Id);
            results = view.Results.ToList();
        }
        object NowOf(StatusInfo s) => PhoneSnapshots.Now(s, _host.Config, _host.PcName, Phones, phone.Id, results);

        // Time used today changes every minute, so on its own it is only sent to a phone with the app open.
        var quiet = JsonSerializer.Serialize(NowOf(status with { UsedToday = new() }), PhoneSnapshots.Json);
        if (watching || view.Sent.GetValueOrDefault("quiet") != quiet)
        {
            await SendAsync("now", NowOf(status));
            view.Sent["quiet"] = quiet;
        }
        if (!watching) return;
        await SendAsync("apps", PhoneSnapshots.Apps(status));
        await SendAsync("activity", PhoneSnapshots.Activity(_host.Activity(now)));

        async Task SendAsync(string slot, object data)
        {
            var json = JsonSerializer.Serialize(data, PhoneSnapshots.Json);
            if (view.Sent.GetValueOrDefault(slot) == json) return;
            _version = Math.Max(_version + 1, relayTime);
            var plain = JsonSerializer.SerializeToUtf8Bytes(new { v = _version, d = data }, PhoneSnapshots.Json);
            await _relay.PutAsync(pc, token, phone.Id, slot, PhoneCrypto.Seal(PhoneCrypto.Decode(phone.DownKey), $"down|{pc}|{phone.Id}|{slot}", plain), ct);
            view.Sent[slot] = json;
        }
    }

    private async Task SendAlertsAsync(string pc, string token, List<PairedPhone> phones, StatusInfo status, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var phone in phones.Where(p => p.Push is not null))
        {
            var view = ViewOf(phone.Id);
            foreach (var request in status.PendingRequests.Where(r => now - r.At < AlertWindow && r.At >= _started.AddMinutes(-2)))
            {
                var key = $"{request.RuleId}|{request.At.ToUnixTimeMilliseconds()}";
                if (view.Alerted.Contains(key)) continue;
                var who = _host.Config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? user.Split('\\').Last() : _host.PcName;
                var alert = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    title = $"{who} asked for more time",
                    body = $"{request.ItemName}, {ActivityLog.Duration(request.Minutes)}",
                    pc,
                    tag = $"{pc}-{request.RuleId}",
                    waiting = status.PendingRequests.Count,
                }, PhoneSnapshots.Json);
                try
                {
                    var sealedAlert = PhoneCrypto.EncryptPush(alert, PhoneCrypto.Decode(phone.Push!.P256dh), PhoneCrypto.Decode(phone.Push.Auth));
                    await _relay.PushAsync(pc, token, phone.Push.Endpoint, PhoneCrypto.Encode(sealedAlert), ct);
                    view.Alerted.Add(key);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException or RelayException { Code: "gone" or "bad endpoint" })
                {
                    _host.Log($"{phone.Name} no longer takes alerts", ex);
                    lock (_gate) Update(phone.Id, p => p with { Push = null });
                    break;
                }
                catch (Exception ex) when (ex is RelayException or HttpRequestException)
                {
                    _host.Log($"Couldn't alert {phone.Name}; will try again", ex);
                    break;
                }
            }
        }
    }

    // ---------- State ----------

    private PhoneView ViewOf(string phoneId)
    {
        lock (_gate)
        {
            if (!_views.TryGetValue(phoneId, out var view)) _views[phoneId] = view = new PhoneView();
            return view;
        }
    }

    private void AddResult(string phoneId, PhoneResult result)
    {
        lock (_gate)
        {
            if (_data.Phones.All(p => p.Id != phoneId)) return;
            var results = ViewOf(phoneId).Results;
            results.Add(result);
            if (results.Count > KeepResults) results.RemoveAt(0);
        }
    }

    private void Update(string phoneId, Func<PairedPhone, PairedPhone> change)
    {
        lock (_gate) Save(_data with { Phones = _data.Phones.Select(p => p.Id == phoneId ? change(p) : p).ToList() });
    }

    /// <summary>A phone the relay doesn't know was disconnected on the phone itself.</summary>
    private void ForgetMissing(List<string> known)
    {
        lock (_gate)
        {
            var missing = _data.Phones.Where(p => !known.Contains(p.Id)).ToList();
            if (missing.Count == 0) return;
            foreach (var p in missing) { _host.Log($"Phone disconnected: {p.Name}"); _views.Remove(p.Id); }
            Save(_data with { Phones = _data.Phones.Except(missing).ToList() });
        }
    }

    private void Save(PhoneLinkData data)
    {
        _data = data;
        _host.SaveLink(data);
    }

    private void DropOldOffers()
    {
        foreach (var o in _offers.Where(o => o.Expires <= DateTimeOffset.Now).ToList()) DropOffer(o);
    }

    private void DropOffer(Offer offer)
    {
        _offers.Remove(offer);
        offer.Key.Dispose();
    }
}
