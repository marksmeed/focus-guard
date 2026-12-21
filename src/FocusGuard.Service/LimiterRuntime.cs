using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Holds the live config and state, reloads them when the files change on disk, and applies changes
/// from the tray app. All access goes through one lock; the enforcer reads a fresh engine each scan.
/// </summary>
public sealed class LimiterRuntime
{
    private const int MaxRecentBlocks = 50;

    private readonly Store _store;
    private readonly ILogger<LimiterRuntime> _log;
    private readonly object _gate = new();
    private readonly LinkedList<BlockEvent> _recentBlocks = new();
    private LimiterConfig _config;
    private LimiterState _state;
    private DateTime _configStamp;
    private DateTime _stateStamp;

    public PinAttemptLimiter PinAttempts { get; } = new();

    public LimiterRuntime(Store store, ILogger<LimiterRuntime> log)
    {
        _store = store;
        _log = log;
        _config = store.LoadConfig();
        _state = store.LoadState();
        if (!File.Exists(store.ConfigPath)) store.SaveConfig(_config);
        _configStamp = Stamp(store.ConfigPath);
        _stateStamp = Stamp(store.StatePath);
    }

    public LimiterConfig Config { get { lock (_gate) return _config; } }

    public LimiterState State { get { lock (_gate) return _state; } }

    /// <summary>Picks up edits made to the files by another process (the other service, or later the phone sync).</summary>
    public void ReloadIfChanged()
    {
        lock (_gate)
        {
            try
            {
                var c = Stamp(_store.ConfigPath);
                if (c != _configStamp) { _config = _store.LoadConfig(); _configStamp = c; _log.LogInformation("Config reloaded"); }
                var s = Stamp(_store.StatePath);
                if (s != _stateStamp) { _state = _store.LoadState(); _stateStamp = s; }
            }
            catch (Exception ex)
            {
                // A half-edited or broken file must never stop enforcement: keep the last good rules.
                _log.LogWarning(ex, "Could not reload config; keeping the previous rules");
            }
        }
    }

    public RuleEngine CreateEngine(DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpired(now);
            return new RuleEngine(_config, _state);
        }
    }

    public bool InMaintenance(DateTimeOffset now) => State.MaintenanceUntil is { } until && until > now;

    public void UpdateState(Func<LimiterState, LimiterState> change)
    {
        lock (_gate)
        {
            _state = change(_state);
            _store.SaveState(_state);
            _stateStamp = Stamp(_store.StatePath);
        }
    }

    public void UpdateConfig(Func<LimiterConfig, LimiterConfig> change)
    {
        lock (_gate)
        {
            _config = change(_config);
            _store.SaveConfig(_config);
            _configStamp = Stamp(_store.ConfigPath);
        }
    }

    public void RecordBlock(BlockEvent e)
    {
        lock (_gate)
        {
            _recentBlocks.AddFirst(e);
            while (_recentBlocks.Count > MaxRecentBlocks) _recentBlocks.RemoveLast();
        }
    }

    public StatusInfo BuildStatus(DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpired(now);
            var mode = new RuleEngine(_config, _state).ActiveMode(now);
            return new StatusInfo
            {
                Mode = mode?.Kind.ToString() ?? "Normal",
                ModeUntil = mode?.Until,
                ActiveOverrides = _state.Overrides.ToList(),
                RecentBlocks = _recentBlocks.ToList(),
                PendingRequests = _state.PendingRequests.ToList(),
                Rules = _config.Rules.Select(r => new RuleSummary(r.Id, r.Name, r.Kind, r.Group)).ToList(),
                PinSet = _config.ParentPin is not null,
                MaintenanceUntil = _state.MaintenanceUntil > now ? _state.MaintenanceUntil : null,
            };
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var expired = _state.Overrides.Any(o => o.Until <= now)
            || _state.PendingRequests.Any(r => r.At < now.AddHours(-12));
        if (!expired) return;
        _state = _state with
        {
            Overrides = _state.Overrides.Where(o => o.Until > now).ToList(),
            PendingRequests = _state.PendingRequests.Where(r => r.At >= now.AddHours(-12)).ToList(),
        };
        _store.SaveState(_state);
        _stateStamp = Stamp(_store.StatePath);
    }

    private static DateTime Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
}
