using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>What the phone link needs from the rest of FocusGuard.</summary>
public interface IPhoneHost
{
    string PcName { get; }
    LimiterConfig Config { get; }
    /// <summary>The time that requests and extra time go by.</summary>
    DateTimeOffset Now => DateTimeOffset.Now;
    /// <summary>Told the relay's time after each contact.</summary>
    void RelayTime(DateTimeOffset time) { }
    StatusInfo Status(DateTimeOffset now);
    List<ActivityEntry> Activity(DateTimeOffset now);
    /// <summary>What FocusGuard changed by itself that no parent has looked at yet.</summary>
    List<ActivityEntry> UnseenChanges(DateTimeOffset now) => new();
    /// <summary>This week and the last one, for the weekly summary.</summary>
    Weeks? Weeks(DateTimeOffset now) => null;
    /// <summary>Runs a parent command that came from a paired phone, so it needs no PIN.</summary>
    IpcResponse Execute(IpcRequest request, PhoneSummary phone);
    /// <summary>Puts rules from a phone, which the parent has just chosen there or seen on another PC, in place of this one's. Throws an <see cref="ArgumentException"/> with what to tell them if it can't.</summary>
    /// <param name="confirmed">The parent has been asked about what <see cref="LockedByHours"/> says.</param>
    void UseRules(IReadOnlyDictionary<string, JsonElement> parts, IReadOnlyDictionary<string, string> saw, bool confirmed, PhoneSummary phone) => throw new NotSupportedException();
    /// <summary>Every account on this PC, if turning account hours on would lock all of them, the parent's too. Otherwise null.</summary>
    List<string>? LockedByHours => null;
    /// <summary>This PC now has the same rules as others, or no longer has.</summary>
    /// <param name="phone">Null at the PC.</param>
    void SharingChanged(RuleSharing? sharing, PhoneSummary? phone) { }
    /// <summary>The report a parent can send to FocusGuard (<see cref="AppReport"/>). Can take a minute.</summary>
    Task<string> MakeReportAsync() => throw new NotSupportedException();
    Task<IpcResponse> SendReportAsync(string report, string? note, string? email, PhoneSummary phone, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>A picture of a website's front page, for the item a request is about or a website. Can take half a minute.</summary>
    Task<SitePreview> PreviewAsync(string? rule, string? site) => throw new NotSupportedException();
    /// <summary>Something is ready for a phone that is waiting for it.</summary>
    void CheckNow() { }
    /// <summary>The relay can be reached again. The PC was online the whole time, so something may have been in the way.</summary>
    void WasCutOff(DateTimeOffset from, DateTimeOffset to) { }
    /// <summary>How FocusGuard's last check of itself went.</summary>
    SelfCheckInfo? SelfCheck => null;
    /// <summary>Notes in the Activity history that a phone was connected or removed.</summary>
    void PhoneChanged(string phoneName, string what);
    /// <summary>The phone connected first is being removed, at the PC or by another phone (<see cref="LimiterConfig.FirstPhoneRemovedAt"/>).</summary>
    void FirstPhoneRemoved() { }
    PhoneLinkData LoadLink();
    void SaveLink(PhoneLinkData data);
    void Log(string message, Exception? error = null);
}

/// <param name="Link">The text for the QR code. It ends with the PC's name, which the phone suggests for its Home Screen icon.</param>
public sealed record PhoneOffer(string Link, DateTimeOffset Expires);

/// <summary>
/// The PC's end of the phone link (see docs/phone-link.md): pairs phones, runs their commands, sends them snapshots of
/// what's going on, and alerts them when the child asks for time. Nothing is sent until a parent connects a phone.
/// </summary>
public sealed class PhoneLink
{
    /// <summary>What Activity says when a phone was disconnected in the phone app, not at the PC.</summary>
    public const string LeftByItself = "Disconnected on the phone";

    public static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(15);
    public const int MaxPhones = 10;
    private const int MaxOffers = 4;
    private const int KeepResults = 10;
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AlertWindow = TimeSpan.FromMinutes(30);
    // The child decides when to ask, so asking again and again mustn't mean an alert every time.
    private static readonly TimeSpan SameItemGap = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BusyPeriod = TimeSpan.FromMinutes(10);
    private const int MaxAlertsPerPeriod = 6;
    /// <summary>A warning that keeps coming back in the same words is sent again only after this long. Activity has them all.</summary>
    public static readonly TimeSpan SameNewsGap = TimeSpan.FromHours(6);
    /// <summary>A warning that can't be sent waits this long, which is as far back as the phone's Activity goes.</summary>
    public static readonly TimeSpan NewsLife = TimeSpan.FromDays(7);
    private const int MaxWaiting = 20;
    /// <summary>How long rules from another PC can wait for this one to be turned on. The same in relay.php. Everything else has to arrive within <see cref="MaxAge"/>.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromDays(14);
    private const string ShareRules = "shareRules", UseRules = "useRules";
    /// <summary>A parent changing rules at the PC often changes several, and gets one alert.</summary>
    private static readonly TimeSpan RulesSettle = TimeSpan.FromMinutes(2);
    /// <summary>More late ones than this share one alert, so a phone isn't flooded once the PC is back.</summary>
    private const int MaxLate = 3;

    private sealed record Offer(string PairId, byte[] Secret, ECDiffieHellman Key, DateTimeOffset Expires);

    /// <summary>What a phone was last sent, kept in memory only.</summary>
    private sealed class PhoneView
    {
        public readonly Dictionary<string, string> Sent = new();
        public readonly List<PhoneResult> Results = new();
        /// <summary>The request last alerted for each item, and when.</summary>
        public readonly Dictionary<string, (DateTimeOffset Asked, DateTimeOffset Sent)> Asked = new();
        /// <summary>When alerts about requests were sent. One alert can be about several items.</summary>
        public readonly List<DateTimeOffset> AskAlerts = new();
        /// <summary>When news that needn't be repeated was last sent, by its words.</summary>
        public readonly Dictionary<(string Title, string Body), DateTimeOffset> Told = new();
        /// <summary>What the alert left at the relay was made from, or null when none is there.</summary>
        public string? Alarm;
        /// <summary>The same for the alert about a PC that says it is turning off and then isn't heard from for days.</summary>
        public string? Away;
        /// <summary>When the phone gave its address for alerts.</summary>
        public DateTimeOffset? AddressAt;
        /// <summary>The report this phone asked for last, once it is made. Kept until it is sent or gets old.</summary>
        public PhoneReport? Report;
        /// <summary>The id of the command that asked for the report being made now, or null.</summary>
        public string? MakingReport;
        /// <summary>One may be at the relay. True at first, because one could be left from before a restart.</summary>
        public bool ReportShown = true;
        /// <summary>The picture of a website this phone asked for last, by the id of the command that asked.</summary>
        public PhonePreview? Preview;
        public bool PreviewShown = true;
    }

    /// <summary>Google can say that a new address is gone until all of its computers know it. That took 5 seconds when it was measured.</summary>
    private static readonly TimeSpan NewAddress = TimeSpan.FromMinutes(2);
    private sealed record PhoneReport(string Id, string? Text, string? Error, DateTimeOffset At);
    private sealed record PhonePreview(string Id, SitePreview What, DateTimeOffset At);
    /// <summary>The phone keeps it once it has it, so it doesn't stay at the relay.</summary>
    private static readonly TimeSpan PreviewLife = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ReportLife = TimeSpan.FromMinutes(30);

    private readonly IPhoneHost _host;
    private readonly PhoneRelay _relay;
    private readonly string _appUrl;
    private readonly object _gate = new();
    private readonly List<Offer> _offers = new();
    private readonly Dictionary<string, PhoneView> _views = new();
    private readonly DateTimeOffset _started;
    private PhoneLinkData _data;
    private readonly HashSet<long> _done = new();
    private long _version;

    public PhoneLink(IPhoneHost host, PhoneRelay relay, string appUrl = PhoneRelay.DefaultAppUrl)
    {
        _host = host;
        _started = host.Now;
        _relay = relay;
        _appUrl = appUrl;
        _data = host.LoadLink();
    }

    /// <summary>Tells this PC when to look for messages, if the relay offers that.</summary>
    public PhoneLine? Line { get; init; }
    /// <summary>True from saying goodbye until the PC wakes. Contact in between doesn't take the goodbye back.</summary>
    public volatile bool Asleep;

    public List<PhoneSummary> Phones
    {
        get { lock (_gate) return _data.Phones.Select(p => SummaryOf(p)).ToList(); }
    }

    /// <summary>Set while this PC has the same rules as others.</summary>
    public RuleSharing? Sharing
    {
        get { lock (_gate) return _data.Sharing; }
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

    /// <summary>Rises with each new code, so the service can look for the new phone straight away.</summary>
    public int OffersMade { get; private set; }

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
        await _relay.RegisterAsync(pc, token, PhonesNow(), ct);

        var secret = RandomNumberGenerator.GetBytes(16);
        var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var offer = new Offer(PhoneCrypto.PairId(secret), secret, key, DateTimeOffset.Now + OfferLifetime);
        await _relay.OfferAsync(pc, token, offer.PairId, ct);
        lock (_gate)
        {
            DropOldOffers();
            while (_offers.Count >= MaxOffers) DropOffer(_offers[0]);
            _offers.Add(offer);
            OffersMade++;
        }
        return new PhoneOffer($"{_appUrl}#1.{pc}.{PhoneCrypto.Encode(secret)}.{PhoneCrypto.Encode(PhoneCrypto.PublicBytes(key))}.{PhoneCrypto.Encode(Encoding.UTF8.GetBytes(_host.PcName))}", offer.Expires);
    }

    /// <summary>Forgets a phone and its keys straight away; the relay is told at the next step.</summary>
    /// <param name="itself">The phone asked for it, so nobody else took it away.</param>
    public bool Remove(string phoneId, bool itself = false)
    {
        // Noted first, so nothing can come between the two.
        if (!itself && Phones.FirstOrDefault()?.Id == phoneId) _host.FirstPhoneRemoved();
        PairedPhone? phone;
        lock (_gate)
        {
            phone = _data.Phones.FirstOrDefault(p => p.Id == phoneId);
            if (phone is null) return false;
            // With no phone left, nobody can carry the rules between the PCs.
            Save(_data with { Sharing = _data.Phones.Count > 1 ? _data.Sharing : null, Phones = _data.Phones.Where(p => p.Id != phoneId).ToList(), Waiting = _data.Waiting.Where(n => n.Phone != phoneId).ToList(), Removed = _data.Removed.Append(phoneId).ToList() });
            _views.Remove(phoneId);
        }
        _host.PhoneChanged(phone.Name, "Removed");
        return true;
    }

    /// <summary>Tells every phone about something a parent would want to know, except the one that did it.</summary>
    /// <param name="again">False when a phone that was told the same in the last <see cref="SameNewsGap"/> needn't hear it again.</param>
    /// <param name="item">The app it is about, so that several that couldn't be closed can share one alert.</param>
    public void Tell(string title, string body, string? exceptPhoneId = null, bool again = true, string? item = null, string? kind = null)
    {
        var now = _host.Now;
        lock (_gate)
        {
            var waiting = _data.Waiting.ToList();
            foreach (var phone in _data.Phones.Where(p => p.Push is not null && p.Id != exceptPhoneId))
            {
                waiting.RemoveAll(n => n.Phone == phone.Id && n.Title == title && n.Body == body);
                waiting.Add(new WaitingNews(phone.Id, title, body, now, again, item, kind));
                if (waiting.Count(n => n.Phone == phone.Id) > MaxWaiting) waiting.Remove(waiting.First(n => n.Phone == phone.Id));
            }
            // Saved, so a restart doesn't lose what couldn't be sent yet.
            if (!waiting.SequenceEqual(_data.Waiting)) Save(_data with { Waiting = waiting });
        }
    }

    /// <summary>What <see cref="CutOff.Online"/> was when it was last saved.</summary>
    private TimeSpan _cutOffSaved;

    /// <summary>The relay couldn't be reached.</summary>
    /// <param name="online">Windows says that the PC is online, so it isn't just the internet being off.</param>
    public void CouldNotReach(bool online)
    {
        var now = _host.Now;
        lock (_gate)
        {
            var cutOff = CutOff.Failed(_data.CutOff, now, online);
            // Not at every try, which would write the file every couple of minutes.
            if (_data.CutOff is null || cutOff.Online - _cutOffSaved >= CutOff.SaveEvery)
            {
                Save(_data with { CutOff = cutOff });
                _cutOffSaved = cutOff.Online;
            }
            else _data = _data with { CutOff = cutOff };
        }
    }

    private void Reached()
    {
        CutOff? was;
        lock (_gate)
        {
            was = _data.CutOff;
            if (was is null) return;
            Save(_data with { CutOff = null });
        }
        if (was.WorthTelling) _host.WasCutOff(was.Since, _host.Now);
    }

    /// <summary>Has the phones told straight away, instead of at the next check.</summary>
    public void CheckNow() => _host.CheckNow();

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
            poll = await _relay.PollAsync(pc, token, _done, Line?.IsOpen == true, Asleep, ct);
        }
        catch (RelayException ex) when (ex.Code == "unknown")
        {
            // The relay has lost its data. Put this PC and its phones back, so nobody has to scan a code again.
            _host.Log("The relay no longer knows this PC; registering again");
            await _relay.RegisterAsync(pc, token, PhonesNow(), ct);
            lock (_gate) foreach (var view in _views.Values) view.Alarm = view.Away = null;
            poll = await _relay.PollAsync(pc, token, Array.Empty<long>(), Line?.IsOpen == true, Asleep, ct);
        }

        _host.RelayTime(DateTimeOffset.FromUnixTimeMilliseconds(poll.Time));
        Reached();
        if (poll.Line is not null) Line?.Use(poll.Line);
        _done.Clear();
        foreach (var message in poll.Messages)
        {
            await HandleAsync(pc, token, message, poll.Time, ct);
            _done.Add(message.Id);
        }
        ForgetMissing(poll.Phones);
        var rulesWait = LookAtRules();

        var now = _host.Now;
        var phones = PhonesNow();
        if (phones.Count > 0)
        {
            var status = _host.Status(now);
            Weeks? weeks = null;
            try { weeks = _host.Weeks(now); }
            catch (Exception ex) { _host.Log("The weekly summary couldn't be made", ex); }
            foreach (var phone in phones)
            {
                var watching = poll.Watching.Contains(phone.Id) || poll.Messages.Any(m => m.Phone == phone.Id);
                // Trouble with one phone mustn't hold up the others.
                try
                {
                    await SendAlertsAsync(pc, token, phone, status, weeks, poll.Time, now, ct);
                    await SendSnapshotsAsync(pc, token, phone, status, weeks, watching, poll.Time, now, ct);
                    await LeaveAlarmAsync(pc, token, phone, status, ct);
                    await LeaveAwayAsync(pc, token, phone, status, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _host.Log($"Couldn't update {phone.Name}; will try again", ex);
                }
            }
        }
        var next = TimeSpan.FromSeconds(Math.Clamp(poll.Next, 1, 900));
        return rulesWait is { } soon && soon < next ? soon : next;
    }

    // ---------- One set of rules for several PCs ----------

    /// <summary>Notices rules that were changed at this PC, and tells the phones once that is done. Returns how long until then, if it isn't yet.</summary>
    private TimeSpan? LookAtRules()
    {
        if (Sharing is not { } before) return null;
        var now = _host.Now;
        var after = SharedRules.Look(before, _host.Config, now);
        TimeSpan? wait = null;
        var tell = false;
        if (after.ToTell is { } changed)
        {
            tell = now - changed >= RulesSettle || now < changed;
            if (tell) after = after with { ToTell = null };
            else wait = RulesSettle - (now - changed) + TimeSpan.FromSeconds(1);
        }
        if (ReferenceEquals(before, after)) return wait;
        lock (_gate)
        {
            if (!ReferenceEquals(_data.Sharing, before)) return null; // A parent has just ended it.
            Save(_data with { Sharing = after });
        }
        if (tell)
            Tell($"Rules changed at {_host.PcName}", $"{SharedRules.Names(after.Changed.Keys)}. Open FocusCollie to use the change on {ModeLine.List(after.With.Select(p => p.Name).ToList())} too, or to put it back.", kind: "rules");
        return wait;
    }

    /// <summary>After a phone changed something here.</summary>
    private void SettleRules(IEnumerable<string> settled)
    {
        var config = _host.Config;
        lock (_gate) if (_data.Sharing is { } sharing) Save(_data with { Sharing = SharedRules.Settle(sharing, config, settled) });
    }

    private PhoneResult StartSharing(PairedPhone phone, PhoneCommand c)
    {
        if (c.Set is not { Length: 22 } || c.Pcs is not { Count: > 0 and <= SharedRules.MostPcs } pcs || pcs.Any(p => p?.Id is not { Length: 22 }) || pcs.Select(p => p.Id).Distinct().Count() != pcs.Count)
            return new PhoneResult(c.Id, false, "Choose which PCs should have the same rules.");
        var config = _host.Config;
        RuleSharing sharing;
        lock (_gate)
        {
            if (pcs.Any(p => p.Id == _data.PcId)) return new PhoneResult(c.Id, false, "Choose which PCs should have the same rules.");
            sharing = SharedRules.Start(c.Set, pcs.Select(p => new SharedPc(p.Id, CleanName(p.Name))).ToList(), config);
            Save(_data with { Sharing = sharing });
        }
        _host.SharingChanged(sharing, SummaryOf(phone));
        return new PhoneResult(c.Id, true);
    }

    /// <summary>This PC goes on with the rules it has, by itself.</summary>
    /// <param name="phone">Null at the PC.</param>
    public bool StopSharing(PhoneSummary? phone = null)
    {
        lock (_gate)
        {
            if (_data.Sharing is null) return false;
            Save(_data with { Sharing = null });
        }
        _host.SharingChanged(null, phone);
        return true;
    }

    private PhoneResult TakeRules(PairedPhone phone, PhoneCommand c)
    {
        if (Sharing?.Set != c.Set) return new PhoneResult(c.Id, false, c.Set is null ? "This PC now has the same rules as others. Look at them again first." : "This PC no longer has the same rules as the others.");
        if (c.NewRules is null || c.Saw is null) return new PhoneResult(c.Id, false, "The rules didn't arrive in one piece. Try again.");
        try
        {
            var parts = SharedRules.Unpack(c.NewRules);
            _host.UseRules(parts, c.Saw, c.Confirmed, SummaryOf(phone));
            SettleRules(parts.Keys);
            return new PhoneResult(c.Id, true);
        }
        catch (ArgumentException ex)
        {
            _host.Log("Rules from a phone couldn't be used", ex);
            return new PhoneResult(c.Id, false, ex.Message);
        }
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

    private sealed record PairBody(string? Pub, string? Name, string? TokenHash);

    private void Pair(string pc, RelayMessage message)
    {
        if (AddPhone(pc, message, _host.Now) is not { } phone) return;
        _host.Log($"Phone connected: {phone.Name}");
        _host.PhoneChanged(phone.Name, "Connected");
        Tell("Another phone was connected", $"{phone.Name} can now control {_host.PcName}. If that isn't right, remove it in Settings.", phone.Id);
    }

    /// <summary>Returns null when the phone is already connected.</summary>
    private PairedPhone? AddPhone(string pc, RelayMessage message, DateTimeOffset now)
    {
        lock (_gate)
        {
            DropOldOffers();
            if (_data.Phones.Any(p => p.Id == message.Phone)) return null; // delivered twice
            if (_data.Phones.Count >= MaxPhones) throw new CryptographicException("Too many phones.");
            foreach (var offer in _offers.ToList())
            {
                byte[] plain;
                try { plain = PhoneCrypto.Open(PhoneCrypto.PairKey(offer.Secret), $"pair|{pc}|{message.Phone}", message.Body); }
                catch (CryptographicException) { continue; }

                var body = JsonSerializer.Deserialize<PairBody>(plain, PhoneSnapshots.Json) ?? throw new JsonException("Empty pairing.");
                if (body.Pub is null || body.TokenHash is not { Length: 64 } || !body.TokenHash.All(char.IsAsciiHexDigitLower)) throw new JsonException("Incomplete pairing.");
                var (up, down) = PhoneCrypto.LinkKeys(offer.Key, PhoneCrypto.Decode(body.Pub), offer.Secret, pc, message.Phone);
                var phone = new PairedPhone
                {
                    Id = message.Phone, Name = CleanName(body.Name), PairedAt = ParentAccounts.DateOf(_host.Config.ParentAccount, now, sure: true), // The relay has just told the time.
                    UpKey = PhoneCrypto.Encode(up), DownKey = PhoneCrypto.Encode(down), TokenHash = body.TokenHash,
                };
                DropOffer(offer);
                Save(_data with { Phones = _data.Phones.Append(phone).ToList() });
                return phone;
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
            // Only rules from another PC can wait for this one to be turned on: free time for one evening mustn't start on another.
            // Until when is inside the seal, so only the phone can say.
            var waited = command.Until is { } until && command.Do == UseRules && command.Set is not null && relayTime >= command.N && relayTime < until && until - command.N <= LongestWait.TotalMilliseconds;
            if (Math.Abs(relayTime - command.N) > MaxAge.TotalMilliseconds && !waited)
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
                if (c.Push is not null && !c.Push.IsValid()) return new PhoneResult(c.Id, false, "This phone's browser gave alert details that can't be used.");
                if (c.Push != phone.Push) ViewOf(phone.Id).AddressAt = _host.Now;
                Update(phone.Id, p => p with { Push = c.Push });
                if (c.Push is null) lock (_gate) Forget(n => n.Phone == phone.Id);
                return new PhoneResult(c.Id, true);

            case "setChangeAlerts":
                if (c.On is not { } wanted) return new PhoneResult(c.Id, false, "Say whether to send them.");
                Update(phone.Id, p => p with { NoChangeAlerts = !wanted });
                return new PhoneResult(c.Id, true);

            case "setWeekAlerts":
                if (c.On is not { } weekly) return new PhoneResult(c.Id, false, "Say whether to send it.");
                Update(phone.Id, p => p with { NoWeekAlerts = !weekly });
                return new PhoneResult(c.Id, true);

            case "setAwayAlerts":
                if (c.On is not { } away) return new PhoneResult(c.Id, false, "Say whether to send it.");
                Update(phone.Id, p => p with { NoAwayAlerts = !away });
                return new PhoneResult(c.Id, true);

            case "setPhoneLanguage":
                if (c.Language is not null && !Words.Known(c.Language)) return new PhoneResult(c.Id, true); // One that only a newer app has: English then.
                Update(phone.Id, p => p with { Language = c.Language is "en" ? null : c.Language });
                return new PhoneResult(c.Id, true);

            case "invite":
                try { return new PhoneResult(c.Id, true, Link: (await CreateOfferAsync(ct)).Link); }
                catch (InvalidOperationException ex) { return new PhoneResult(c.Id, false, ex.Message); }

            case "removePhone":
                return c.Phone is not null && Remove(c.Phone, itself: c.Phone == phone.Id) ? new PhoneResult(c.Id, true) : new PhoneResult(c.Id, false, "That phone isn't connected any more.");

            case ShareRules:
                return StartSharing(phone, c);

            case UseRules:
                LookAtRules();
                return TakeRules(phone, c);

            case IpcCommands.StopSharing:
                StopSharing(SummaryOf(phone));
                return new PhoneResult(c.Id, true);

            case IpcCommands.MakeReport:
                MakeReport(phone.Id, c.Id);
                return new PhoneResult(c.Id, true);

            case IpcCommands.PreviewSite:
                MakePreview(phone.Id, c);
                return new PhoneResult(c.Id, true);

            case IpcCommands.SendReport:
                PhoneReport? report;
                lock (_gate) report = ViewOf(phone.Id).Report;
                // Only what the parent was shown is ever sent.
                if (report?.Text is null || report.Id != c.Report) return new PhoneResult(c.Id, false, "That report is too old. Make a new one, then send it.");
                var sent = await _host.SendReportAsync(report.Text, c.Note, c.Email, SummaryOf(phone), ct);
                if (sent.Ok) lock (_gate) if (ViewOf(phone.Id).Report == report) ViewOf(phone.Id).Report = null;
                return new PhoneResult(c.Id, sent.Ok, sent.Error);

            case IpcCommands.SetAppGroup:
                var app = _host.Status(_host.Now).SeenApps.FirstOrDefault(a => PhoneSnapshots.AppId(a.Path) == c.App);
                if (app is null) return new PhoneResult(c.Id, false, "That app isn't on the PC's list any more.");
                return Run(phone, c, new IpcRequest { Command = c.Do, ExePath = app.Path, Group = c.Group, GroupId = c.GroupId });

            case IpcCommands.SetHomeworkItem:
                string? program = null;
                if (c.App is not null && (program = _host.Status(_host.Now).SeenApps.FirstOrDefault(a => PhoneSnapshots.AppId(a.Path) == c.App)?.Path) is null)
                    return new PhoneResult(c.Id, false, "That app isn't on the PC's list any more.");
                return Run(phone, c, new IpcRequest { Command = c.Do, ExePath = program, Site = program is null ? c.Site : null, Enabled = c.On });

            case IpcCommands.SetSiteLimit:
            case IpcCommands.RemoveSiteLimit:
                return Run(phone, c, new IpcRequest { Command = c.Do, SiteLimit = new SiteLimit { Site = c.Site ?? "", DailyLimitMinutes = c.Minutes, WeekendLimitMinutes = c.WeekendMinutes } });

            case IpcCommands.SetWord:
                return Run(phone, c, new IpcRequest { Command = c.Do }); // Only ever to remove it.

            case IpcCommands.SetParentPassword:
                return Run(phone, c, new IpcRequest { Command = c.Do, Password = c.Password });

            case IpcCommands.CancelParentPassword:
            case IpcCommands.StartOverride:
            case IpcCommands.ClearOverrides:
            case IpcCommands.DeclineRequest:
            case IpcCommands.SetEnabled:
            case IpcCommands.EndLearning:
            case IpcCommands.SetDefaultGroup:
            case IpcCommands.SetAutoSort:
            case IpcCommands.SetPin:
            case IpcCommands.SetWebsites:
            case IpcCommands.SetOtherBrowsers:
            case IpcCommands.SetSiteGroup:
            case IpcCommands.RemoveSite:
            case IpcCommands.SetSiteDefault:
            case IpcCommands.DismissSite:
            case IpcCommands.ChangesSeen:
            case IpcCommands.UndoChange:
            case IpcCommands.CancelPinReset:
            case IpcCommands.AllowPinReset:
            case IpcCommands.AllowParentAccount:
            case IpcCommands.RefuseParentAccount:
            case IpcCommands.SetParentLock:
            case IpcCommands.SetPinAtPc:
            case IpcCommands.CheckForUpdates:
            case IpcCommands.CheckSelfNow:
                return Run(phone, c, new IpcRequest
                {
                    Command = c.Do, Kind = c.Kind, RuleId = c.Rule, RuleIds = c.Rules, DeclineRuleIds = c.NotRules, Minutes = c.Minutes, EndMinutes = c.EndMinutes, Enabled = c.On, Group = c.Group, GroupId = c.GroupId, Site = c.Site, NewPin = c.NewPin, Code = c.Ask, SeenUpTo = c.SeenUpTo,
                });

            default:
                return new PhoneResult(c.Id, false, "This PC's FocusCollie is too old for that. Update it and try again.");
        }
    }

    /// <summary>In the background, because it can take a minute and other commands shouldn't wait for it.</summary>
    private void MakeReport(string phoneId, string id)
    {
        var view = ViewOf(phoneId);
        lock (_gate)
        {
            var making = view.MakingReport is not null;
            view.MakingReport = id; // Asked again: the one being made will do for that.
            if (making) return;
        }
        _ = Task.Run(async () =>
        {
            string? text = null;
            try { text = await _host.MakeReportAsync(); }
            catch (Exception ex) { _host.Log("The report couldn't be made", ex); }
            var now = _host.Now;
            lock (_gate)
            {
                view.Report = new PhoneReport(view.MakingReport!, text, text is null ? "The report couldn't be made. Try again." : null, now);
                view.MakingReport = null;
            }
            _host.CheckNow();
        });
    }

    /// <summary>In the background too. A phone that asks for another website before the first is ready gets only the last.</summary>
    private void MakePreview(string phoneId, PhoneCommand c)
    {
        var view = ViewOf(phoneId);
        _ = Task.Run(async () =>
        {
            SitePreview what;
            try { what = await _host.PreviewAsync(c.Rule, c.Site); }
            catch (Exception ex)
            {
                _host.Log("The picture of a website couldn't be made", ex);
                what = new SitePreview { Problem = SitePreviews.CantHere };
            }
            var now = _host.Now;
            lock (_gate) view.Preview = new PhonePreview(c.Id, what, now);
            _host.CheckNow();
        });
    }

    private static PhoneSummary SummaryOf(PairedPhone phone) => new(phone.Id, phone.Name, phone.PairedAt, phone.Push is not null, !phone.NoChangeAlerts, !phone.NoWeekAlerts, !phone.NoAwayAlerts);

    private PhoneResult Run(PairedPhone phone, PhoneCommand c, IpcRequest request)
    {
        LookAtRules(); // So a change made at the PC a moment ago isn't taken for this phone's.
        var response = _host.Execute(request, SummaryOf(phone));
        SettleRules(Array.Empty<string>());
        return new PhoneResult(c.Id, response.Ok, response.Error);
    }

    // ---------- Messages to phones ----------

    private async Task SendSnapshotsAsync(string pc, string token, PairedPhone phone, StatusInfo status, Weeks? weeks, bool watching, long relayTime, DateTimeOffset now, CancellationToken ct)
    {
        PhoneView view;
        List<PhoneResult> results;
        lock (_gate)
        {
            view = ViewOf(phone.Id);
            results = view.Results.ToList();
        }
        object NowOf(StatusInfo s, bool quietly = false) => PhoneSnapshots.Now(s, _host.Config, _host.PcName, Phones, phone.Id, results, weeks, quietly, _host.SelfCheck, now, Sharing, phone.Language);

        // Time used today changes every minute, so on its own it is only sent to a phone with the app open.
        var quiet = JsonSerializer.Serialize(NowOf(status with { UsedToday = new() }, true), PhoneSnapshots.Json);
        if (watching || view.Sent.GetValueOrDefault("quiet") != quiet)
        {
            await SendAsync("now", NowOf(status));
            view.Sent["quiet"] = quiet;
        }
        PhoneReport? report;
        lock (_gate)
        {
            if (view.Report is { } old && now - old.At > ReportLife) view.Report = null;
            report = view.Report;
        }
        // An empty one takes the last one away.
        if (report is not null || view.ReportShown)
        {
            if (report is not null) view.ReportShown = true;
            try
            {
                await SendAsync("report", new { id = report?.Id, text = report?.Text, error = Said(report?.Error) });
                view.ReportShown = report is not null; // Only once it has gone, so a send that fails is tried again.
            }
            catch (RelayException ex) when (ex.Code == "bad slot")
            {
                lock (_gate) view.Report = null;
                view.ReportShown = false;
                if (report is not null) _host.Log("The relay doesn't take reports yet", ex);
            }
        }
        PhonePreview? preview;
        lock (_gate)
        {
            if (view.Preview is { } seen && now - seen.At > PreviewLife) view.Preview = null;
            preview = view.Preview;
        }
        if (preview is not null || view.PreviewShown)
        {
            if (preview is not null) view.PreviewShown = true;
            try
            {
                await SendAsync("preview", new { id = preview?.Id, site = preview?.What.Site, picture = preview?.What.Picture, problem = Said(preview?.What.Problem), blurred = preview?.What.Blurred, about = Said(preview?.What.About) });
                view.PreviewShown = preview is not null;
            }
            catch (RelayException ex) when (ex.Code == "bad slot")
            {
                lock (_gate) view.Preview = null;
                view.PreviewShown = false;
                if (preview is not null) _host.Log("The relay doesn't take pictures yet", ex);
            }
        }
        // Shared ones also when nobody has the app open: this PC may be off by the time the parent compares it with the others.
        var sharing = Sharing;
        if (sharing is not null || watching)
        {
            try { await SendAsync("rules", PhoneSnapshots.Rules(sharing, _host.Config, _host.LockedByHours)); }
            catch (RelayException ex) when (ex.Code == "bad slot") { _host.Log("The relay doesn't take rules yet", ex); }
            catch (RelayException ex) when (ex.Code == "bad body") { _host.Log("The relay didn't take the rules", ex); } // The rest still goes.
        }
        if (!watching) return;
        await SendAsync("apps", PhoneSnapshots.Apps(status));
        await SendAsync("activity", PhoneSnapshots.Activity(_host.Activity(now), status, _host.Config, phone.Language));
        await SendAsync("sites", PhoneSnapshots.Sites(status, phone.Language));

        string? Said(string? text) => text is null ? null : Words.In(phone.Language, text);

        Task SendAsync(string slot, object data) => SendSnapshotAsync(pc, token, phone, view, slot, data, relayTime, ct);
    }

    private async Task SendSnapshotAsync(string pc, string token, PairedPhone phone, PhoneView view, string slot, object data, long relayTime, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(data, PhoneSnapshots.Json);
        if (view.Sent.GetValueOrDefault(slot) == json) return;
        _version = Math.Max(_version + 1, relayTime);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new { v = _version, d = data }, PhoneSnapshots.Json);
        await _relay.PutAsync(pc, token, phone.Id, slot, PhoneCrypto.Seal(PhoneCrypto.Decode(phone.DownKey), $"down|{pc}|{phone.Id}|{slot}", plain), ct);
        view.Sent[slot] = json;
    }

    private async Task SendAlertsAsync(string pc, string token, PairedPhone phone, StatusInfo status, Weeks? weeks, long relayTime, DateTimeOffset now, CancellationToken ct)
    {
        if (phone.Push is null) return;
        var view = ViewOf(phone.Id);
        try
        {
            List<WaitingNews> notices;
            lock (_gate)
            {
                foreach (var old in view.Told.Where(t => now < t.Value || now - t.Value >= SameNewsGap).Select(t => t.Key).ToList()) view.Told.Remove(old);
                Forget(n => n.Phone == phone.Id && (now - n.At > NewsLife || (!n.Again && view.Told.ContainsKey((n.Title, n.Body)))));
                notices = _data.Waiting.Where(n => n.Phone == phone.Id).ToList();
            }
            if (notices.Count > 0)
            {
                // Tapping the alert opens Activity, so what it is about goes first: the PC may be off by the time the parent looks.
                try { await SendSnapshotAsync(pc, token, phone, view, "activity", PhoneSnapshots.Activity(_host.Activity(now), status, _host.Config, phone.Language), relayTime, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { _host.Log($"Couldn't send {phone.Name} the latest activity before an alert", ex); }
            }
            var late = notices.Where(n => now - n.At > LateNews.Late).ToList();
            if (late.Count <= MaxLate) late.Clear();
            // What stops one app from being closed usually stops them all, so those share one alert.
            foreach (var together in notices.GroupBy(n => late.Contains(n) ? late : n.Item is not null && AppReport.IsCannotClose(n.Body) ? "can't close" : (object)n))
            {
                var news = together.ToList();
                var (title, body) = ReferenceEquals(together.Key, late) ? LateNews.Several(news, _host.PcName, now)
                    : news.Count == 1 ? (news[0].Title, news[0].Body) : AppReport.CannotCloseSeveral(news.Select(n => n.Item!).ToList(), _host.PcName, news[^1].Body);
                if (!ReferenceEquals(together.Key, late)) body = LateNews.Dated(body, news[^1].At, now);
                // Each kind has its own place on the phone, so one that hasn't been read isn't replaced by another.
                await SendAsync(title, body, ReferenceEquals(together.Key, late) ? WaitingNews.TagFor("late") : news.Count == 1 ? news[0].Tag : WaitingNews.TagFor("can't close"), news.All(n => n.Kind == "rules") ? "home" : "activity");
                lock (_gate)
                {
                    foreach (var notice in news.Where(n => !n.Again)) view.Told[(notice.Title, notice.Body)] = now;
                    Forget(news.Contains);
                }
            }

            await TellChangesAsync();
            await TellWeekAsync();

            view.AskAlerts.RemoveAll(sent => now - sent >= BusyPeriod);
            // One alert for everything asked for in one go.
            foreach (var ask in Asks.From(status.PendingRequests.Where(r => now - r.At < AlertWindow && r.At >= _started.AddMinutes(-2))))
            {
                if (ask.Items.All(r => view.Asked.TryGetValue(r.RuleId, out var last) && (last.Asked == r.At || now - last.Sent < SameItemGap))) continue;
                if (view.AskAlerts.Count >= MaxAlertsPerPeriod) break;
                var who = _host.Config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? user.Split('\\').Last() : _host.PcName;
                await SendAsync(Rewards.IsRequest(ask.Items[0].RuleId) ? $"{who} earned some extra time" : $"{who} asked for more time", $"{ask.Names}, {ActivityLog.Duration(ask.Minutes)}", PhoneSnapshots.AppId(ask.Items[0].RuleId));
                view.AskAlerts.Add(now);
                foreach (var item in ask.Items) view.Asked[item.RuleId] = (item.At, now);
            }
            foreach (var old in view.Asked.Where(a => now - a.Value.Sent > AlertWindow).Select(a => a.Key).ToList()) view.Asked.Remove(old);
        }
        catch (RelayException ex) when (ex.Code == "gone" && now - view.AddressAt is { } age && age >= TimeSpan.Zero && age < NewAddress)
        {
            _host.Log($"{phone.Name}'s new address for alerts isn't known yet; will try again", ex);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or RelayException { Code: "gone" or "bad endpoint" })
        {
            _host.Log($"{phone.Name} no longer takes alerts", ex);
            // Unless the phone has just given a new address.
            Update(phone.Id, p => p.Push == phone.Push ? p with { Push = null } : p);
            lock (_gate) if (_data.Phones.Any(p => p.Id == phone.Id && p.Push is null)) Forget(n => n.Phone == phone.Id);
        }
        catch (Exception ex) when (ex is RelayException or HttpRequestException)
        {
            _host.Log($"Couldn't alert {phone.Name}; will try again", ex);
        }

        async Task TellChangesAsync()
        {
            if (phone.NoChangeAlerts || !status.Enabled || status.ChangesUnseen == 0) return;
            var told = phone.ChangesToldAt;
            var changes = OwnChanges.ToTell(_host.UnseenChanges(now), told ?? phone.PairedAt, told?.ToOffset(now.Offset).Date == now.Date, now);
            if (changes.Count == 0) return;
            var (title, body) = OwnChanges.Notification(changes, _host.PcName);
            await SendAsync(title, body, "changes", "changes");
            Update(phone.Id, p => p with { ChangesToldAt = now });
        }

        async Task TellWeekAsync()
        {
            if (phone.NoWeekAlerts || !status.Enabled || weeks?.ToTell(phone.WeekTold, phone.PairedAt) is not { } week) return;
            var child = _host.Config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? user.Split('\\').Last() : null;
            var (title, body) = Weeks.Notification(week, child, _host.PcName);
            await SendAsync(title, body, "week", week == weeks.This ? "week" : "lastweek");
            Update(phone.Id, p => p with { WeekTold = week.From });
            // So that the numbers in the app are up to date, even if the PC is off by the time the parent looks.
            view.Sent.Remove("quiet");
        }

        async Task SendAsync(string title, string body, string about, string? open = null)
        {
            var (shown, more) = (Words.In(phone.Language, title), Words.In(phone.Language, body));
            // The app finds the app an alert is about by the English words.
            var alert = new
            {
                title = shown, body = Shorten(more, more == body ? 200 : 260), pc, tag = $"{pc}-{about}", open, waiting = Asks.From(status.PendingRequests).Count,
                english = shown == title && more == body ? null : new { title, body = Shorten(body) },
            };
            await _relay.PushAsync(pc, token, phone.Push.Endpoint, Sealed(alert, phone.Push), ct);
        }
    }

    /// <summary>An alert that only this phone can read.</summary>
    internal static string Sealed(object alert, PushSubscription push) =>
        PhoneCrypto.Encode(PhoneCrypto.EncryptPush(JsonSerializer.SerializeToUtf8Bytes(alert, PhoneSnapshots.Json), PhoneCrypto.Decode(push.P256dh), PhoneCrypto.Decode(push.Auth)));

    /// <summary>Takes news off the list of what still has to be sent.</summary>
    private void Forget(Func<WaitingNews, bool> which)
    {
        var left = _data.Waiting.Where(n => !which(n)).ToList();
        if (left.Count < _data.Waiting.Count) Save(_data with { Waiting = left });
    }

    /// <summary>
    /// Leaves an alert at the relay for it to send if this PC stops asking without saying why. It is sealed beforehand,
    /// because by then the PC can't do it and the relay can't read or write alerts.
    /// </summary>
    private async Task LeaveAlarmAsync(string pc, string token, PairedPhone phone, StatusInfo status, CancellationToken ct)
    {
        var view = ViewOf(phone.Id);
        // An alert that went wrong may have just taken the address away.
        PushSubscription? push;
        lock (_gate) push = _data.Phones.FirstOrDefault(p => p.Id == phone.Id)?.Push;
        if (!status.Enabled) push = null; // Nothing is being blocked, so it doesn't matter.
        var child = _host.Config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? user.Split('\\').Last() : null;
        var made = push is null ? null : $"{push.Endpoint}|{push.P256dh}|{child}|{phone.Language}";
        if (made == view.Alarm) return;
        if (push is null)
        {
            await _relay.AlarmAsync(pc, token, phone.Id, null, null, ct);
        }
        else
        {
            var alert = new
            {
                title = Words.In(phone.Language, $"Not heard from {(child is null ? _host.PcName : $"{child}’s PC")}"),
                body = Words.In(phone.Language, $"It stopped answering and didn’t say that it was going to sleep or shutting down. It may have lost its power or internet. If {child ?? "your child"} is using it, have a look."),
                pc, tag = $"{pc}-quiet", open = "activity",
            };
            await _relay.AlarmAsync(pc, token, phone.Id, push.Endpoint, Sealed(alert, push), ct);
        }
        view.Alarm = made;
    }

    /// <summary>
    /// Leaves another alert there, for when the PC says it is turning off and then nothing is heard for two days. From outside,
    /// a PC that is off looks the same as one that is used while something keeps FocusGuard from getting online.
    /// </summary>
    private async Task LeaveAwayAsync(string pc, string token, PairedPhone phone, StatusInfo status, CancellationToken ct)
    {
        var view = ViewOf(phone.Id);
        PushSubscription? push;
        lock (_gate) push = _data.Phones.FirstOrDefault(p => p.Id == phone.Id) is { NoAwayAlerts: false } p ? p.Push : null;
        if (!status.Enabled) push = null;
        var name = _host.Config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? $"{user.Split('\\').Last()}’s PC" : _host.PcName;
        var made = push is null ? "" : $"{push.Endpoint}|{push.P256dh}|{name}|{phone.Language}";
        if (made == view.Away) return;
        try
        {
            await _relay.AwayAsync(pc, token, phone.Id, push?.Endpoint, push is null ? null : Sealed(new
            {
                title = Words.In(phone.Language, $"No word from {name} for 2 days"),
                body = Words.In(phone.Language, "It said it was going to sleep or turning off. If it has only been off, all is well. If it has been used since, something may be keeping FocusCollie from getting online."),
                pc, tag = $"{pc}-away", open = "activity",
            }, push), ct);
        }
        catch (RelayException ex) when (ex.Code == "bad op") { _host.Log("The relay doesn't take this alert yet", ex); }
        view.Away = made;
    }

    /// <summary>Tells the relay that this PC is about to go quiet, so that parents aren't alerted. The next step undoes it, unless <see cref="Asleep"/>.</summary>
    /// <param name="removing">FocusGuard is being removed with the PIN, so parents needn't be told after two days either.</param>
    public async Task SayGoodbyeAsync(CancellationToken ct, bool removing = false)
    {
        string? pc, token;
        List<string> phones;
        lock (_gate)
        {
            (pc, token) = _data.Phones.Count > 0 ? (_data.PcId, _data.PcToken) : (null, null);
            phones = _data.Phones.Select(p => p.Id).ToList();
        }
        if (pc is null || token is null) return;
        await _relay.ByeAsync(pc, token, ct);
        if (!removing) return;
        foreach (var phone in phones)
        {
            ViewOf(phone).Away = null; // Left again if FocusGuard stays after all.
            try { await _relay.AwayAsync(pc, token, phone, null, null, ct); }
            catch (RelayException ex) { _host.Log("Couldn't take back the alert for days without word", ex); }
        }
    }

    private static string Shorten(string text, int most = 200) => text.Length <= most ? text : text[..(most - 1)] + "…";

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
        List<PairedPhone> missing;
        lock (_gate)
        {
            missing = _data.Phones.Where(p => !known.Contains(p.Id)).ToList();
            if (missing.Count == 0) return;
            foreach (var p in missing) _views.Remove(p.Id);
            Save(_data with { Sharing = _data.Phones.Count > missing.Count ? _data.Sharing : null, Phones = _data.Phones.Except(missing).ToList(), Waiting = _data.Waiting.Where(n => missing.All(p => p.Id != n.Phone)).ToList() });
        }
        foreach (var p in missing) _host.PhoneChanged(p.Name, LeftByItself);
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
