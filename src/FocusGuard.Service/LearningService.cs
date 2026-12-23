using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks after learning mode: checks the running programs first when a parent skipped it, says when its days are over, and
/// sends the names of unknown programs if a parent said yes. It also collects what was found out about programs.
/// </summary>
public sealed class LearningService : BackgroundService
{
#if DEBUG
    // For testing against a local copy, the same as the report's address.
    public static readonly Uri ProgramsUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_PROGRAMS") ?? "https://focusguard.uk/api/programs.php");
    private static readonly Uri AnswersUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_ANSWERS") ?? ProgramAnswers.Url);
#else
    public static readonly Uri ProgramsUrl = new("https://focusguard.uk/api/programs.php");
    private static readonly Uri AnswersUrl = new(ProgramAnswers.Url);
#endif
    /// <summary>How often answers are collected after a name was sent, and otherwise.</summary>
    private static readonly TimeSpan CollectSoon = TimeSpan.FromMinutes(10), CollectLater = TimeSpan.FromHours(6);
    private static readonly TimeSpan WaitForAnswers = TimeSpan.FromHours(6);
    private static readonly TimeSpan CountEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CheckFirstWithin = TimeSpan.FromMinutes(3);

    private readonly LimiterRuntime _runtime;
    private readonly PipeServer _pipe;
    private readonly Store _store;
    private readonly ILogger<LearningService> _log;
    private readonly long _started = Environment.TickCount64;
    private long _countedAt = long.MinValue / 2;
    private bool _lookedAt;
    private long _sendAt;
    private DateTimeOffset? _nothingToSendSince;
    private (bool Soon, DateTimeOffset? From) _yes;
    private long _collectAt;
    private long? _sentAt;
    private EntityTagHeaderValue? _answersTag;

    public LearningService(LimiterRuntime runtime, PipeServer pipe, Store store, ILogger<LearningService> log)
    {
        _runtime = runtime;
        _pipe = pipe;
        _store = store;
        _log = log;
        _yes = (runtime.Config.SendSoon, runtime.Config.SendUnknownFrom);
        _sendAt = Environment.TickCount64 + (long)TimeSpan.FromMinutes(1).TotalMilliseconds;
        _collectAt = Environment.TickCount64 + (long)TimeSpan.FromMinutes(4).TotalMilliseconds;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var checkedFirst = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { break; }
            try
            {
                var now = TrustedClock.Now;
                if (_runtime.InMaintenance(now)) continue;
                checkedFirst = checkedFirst || await Task.Run(() => _runtime.CheckFirstNow(now, Environment.TickCount64 - _started > CheckFirstWithin.TotalMilliseconds), stoppingToken);
                if (_runtime.Config.Learning is not null) await Task.Run(() => FollowLearning(now), stoppingToken);
                await SendUnknownAsync(now, stoppingToken);
                await CollectAnswersAsync(now, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Learning mode's check failed");
            }
        }
    }

    private void FollowLearning(DateTimeOffset now)
    {
        var tell = Learning.ShouldTell(_runtime.Config, _runtime.State.LearningToldAt, now, _runtime.State.LearningReadyAt);
        var looked = _runtime.AppsLookedAt;
        if (!tell && looked == _lookedAt && Environment.TickCount64 - _countedAt < CountEvery.TotalMilliseconds) return;
        (_countedAt, _lookedAt) = (Environment.TickCount64, looked);
        var found = _runtime.WhatWeFound(now);
        var config = _runtime.Config;
        if (looked && !Learning.IsEarly(config, _runtime.State.LearningReadyAt, now) && now < config.Learning?.Until && Learning.IsReady(config, found, now))
        {
            _runtime.UpdateState(s => s with { LearningReadyAt = now });
            tell = Learning.ShouldTell(config, _runtime.State.LearningToldAt, now, now);
        }
        if (!tell) return;
        var early = Learning.IsEarly(config, _runtime.State.LearningReadyAt, now);
        _runtime.UpdateState(s => s with { LearningToldAt = now });
        var (waiting, unknown, choose) = (ProgramGuide.Waiting(found, config.Groups), found.Count(i => i.StaysOpen), ProgramGuide.ToChoose(found, config.Groups));
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Learning mode", early ? Learning.ReadyText(waiting, unknown, choose) : Learning.FinishedText(waiting, choose)));
        if (early) _pipe.Phones?.Tell(Learning.ReadyTitle, Learning.ReadyText(waiting, unknown, choose, Environment.MachineName) + (waiting + unknown + choose > 0 ? " Open FocusCollie to start." : ""));
        else _pipe.Phones?.Tell("Learning has finished", Learning.FinishedText(waiting, choose) + " Unsorted programs stay open until you start blocking.");
        _log.LogInformation("Blocking can start; told the parent");
    }

    /// <summary>
    /// Sends one unknown program, then waits a while. Nothing about the PC goes with them, not even FocusGuard's version.
    /// </summary>
    private async Task SendUnknownAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (!MaySend(now)) return;
        var soon = _runtime.Config.SendSoon;
        // After a new yes the next look is at once, however long the last one left to wait.
        var yes = (soon, _runtime.Config.SendUnknownFrom);
        if (yes != _yes) (_yes, _sendAt) = (yes, 0);
        var newest = _runtime.NewestListed;
        // Making the list looks at every program's file, so with nothing to send it is only made sooner for a new program.
        if (Environment.TickCount64 < _sendAt && !(soon && newest > _nothingToSendSince)) return;
        _nothingToSendSince = null;
        void Again(double minutes) => _sendAt = Environment.TickCount64 + (long)TimeSpan.FromMinutes(minutes).TotalMilliseconds;
        Again(15 + Random.Shared.Next(soon ? 1 : 30));
        // The parent may change their mind while the list is being made.
        if (UnknownPrograms.Next(await Task.Run(() => _runtime.WhatWeFound(now), ct), _runtime.SentPrograms, Random.Shared, now, soon) is not { } program)
        {
            _nothingToSendSince = newest;
            return;
        }
        if (!MaySend(TrustedClock.Now)) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var reply = await http.PostAsJsonAsync(ProgramsUrl, program, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), ct);
        // One the website won't take is not tried again.
        if (!reply.IsSuccessStatusCode && reply.StatusCode != HttpStatusCode.BadRequest) return;
        _runtime.NoteSent(program);
        if (soon) Again(0.5 + Random.Shared.NextDouble());
        _sentAt = Environment.TickCount64;
        _collectAt = Math.Min(_collectAt, _sentAt.Value + (long)CollectSoon.TotalMilliseconds);
    }

    /// <summary>
    /// Collects what was found out about programs: every 10 minutes for some hours after a name was sent, and otherwise with
    /// the other lists. They only tell parents something, so a file that isn't right is left out without more ado.
    /// </summary>
    private async Task CollectAnswersAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (Environment.TickCount64 < _collectAt) return;
        var waiting = _sentAt is { } sent && Environment.TickCount64 - sent < WaitForAnswers.TotalMilliseconds;
        _collectAt = Environment.TickCount64 + (long)(waiting ? CollectSoon : CollectLater).TotalMilliseconds;
        if (!waiting && !_runtime.Config.AutoUpdate) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = ProgramAnswers.MaxBytes };
        using var ask = new HttpRequestMessage(HttpMethod.Get, AnswersUrl);
        if (_answersTag is not null) ask.Headers.IfNoneMatch.Add(_answersTag);
        using var reply = await http.SendAsync(ask, ct);
        if (!reply.IsSuccessStatusCode) return; // Nothing new, or no answers yet.
        var file = await reply.Content.ReadAsByteArrayAsync(ct);
        if (ProgramAnswers.Read(file) is not { } answers)
        {
            _log.LogWarning("The answers about unknown programs aren't valid; ignoring them");
            return;
        }
        _answersTag = reply.Headers.ETag;
        if (!ProgramAnswers.Use(answers)) return;
        _store.SaveProgramAnswers(file);
        _log.LogInformation("Collected answers about {Count} programs", answers.Answers.Count);
        await Task.Run(() => _runtime.WhatWeFound(now), ct); // Counts the suggestions again.
        _countedAt = long.MinValue / 2; // These may be the last ones learning was waiting for.
    }

    private bool MaySend(DateTimeOffset now) => _runtime.Config is { SendUnknown: true, SendUnknownFrom: { } from } && now >= from;
}
