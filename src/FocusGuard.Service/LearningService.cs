using System.Net.Http.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks after learning mode: checks the running programs first when a parent skipped it, says when its days are over, and
/// sends the names of unknown programs if a parent said yes.
/// </summary>
public sealed class LearningService : BackgroundService
{
#if DEBUG
    // For testing against a local copy, the same as the report's address.
    public static readonly Uri ProgramsUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_PROGRAMS") ?? "https://focusguard.uk/api/programs.php");
#else
    public static readonly Uri ProgramsUrl = new("https://focusguard.uk/api/programs.php");
#endif
    private static readonly TimeSpan CountEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CheckFirstWithin = TimeSpan.FromMinutes(3);

    private readonly LimiterRuntime _runtime;
    private readonly PipeServer _pipe;
    private readonly ILogger<LearningService> _log;
    private readonly long _started = Environment.TickCount64;
    private long _countedAt = long.MinValue / 2;
    private long _sendAt;

    public LearningService(LimiterRuntime runtime, PipeServer pipe, ILogger<LearningService> log)
    {
        _runtime = runtime;
        _pipe = pipe;
        _log = log;
        _sendAt = Environment.TickCount64 + (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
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
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Learning mode's check failed");
            }
        }
    }

    private void FollowLearning(DateTimeOffset now)
    {
        var tell = Learning.ShouldTell(_runtime.Config, _runtime.State.LearningToldAt, now);
        if (!tell && Environment.TickCount64 - _countedAt < CountEvery.TotalMilliseconds) return;
        _countedAt = Environment.TickCount64;
        var found = _runtime.WhatWeFound(now);
        if (!tell) return;
        _runtime.UpdateState(s => s with { LearningToldAt = now });
        var needYou = found.Count(i => !i.Decided && !i.AlwaysOpen);
        var text = Learning.FinishedText(found.Count - needYou, needYou);
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Learning mode", text));
        _pipe.Phones?.Tell("Learning has finished", text + " Programs on no list stay open until you start blocking, in the Parent panel on the PC.");
        _log.LogInformation("Learning has finished; told the parent");
    }

    /// <summary>
    /// Sends a few unknown programs, then waits an hour or two. Nothing about the PC goes with them, not even FocusGuard's version.
    /// </summary>
    private async Task SendUnknownAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (Environment.TickCount64 < _sendAt || !MaySend(now)) return;
        _sendAt = Environment.TickCount64 + (long)TimeSpan.FromMinutes(60 + Random.Shared.Next(60)).TotalMilliseconds;
        var next = UnknownPrograms.Next(await Task.Run(() => _runtime.WhatWeFound(now), ct), _runtime.SentPrograms, Random.Shared);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        foreach (var program in next)
        {
            // The parent may have changed their mind while the list was being made.
            if (!MaySend(TrustedClock.Now)) return;
            using var reply = await http.PostAsJsonAsync(ProgramsUrl, program, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), ct);
            // One the website won't take is not tried again.
            if (reply.IsSuccessStatusCode || reply.StatusCode == System.Net.HttpStatusCode.BadRequest) _runtime.NoteSent(new[] { program });
            else return;
        }
    }

    private bool MaySend(DateTimeOffset now) => _runtime.Config is { SendUnknown: true, SendUnknownFrom: { } from } && now >= from;
}
