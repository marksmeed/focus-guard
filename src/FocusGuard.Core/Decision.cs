namespace FocusGuard.Core;

public sealed record Decision(bool Allowed, string Reason, Rule? Rule)
{
    private readonly Lazy<DateTimeOffset?>? _next;

    /// <summary>When something blocked is next allowed. Worked out when asked for: most answers are only checked for yes or no.</summary>
    public DateTimeOffset? NextAllowedAt => _next?.Value;

    public Decision WithNext(Func<DateTimeOffset?> next) => new(this, next);

    private Decision(Decision from, Func<DateTimeOffset?> next) : this(from) => _next = new(next);

    public static Decision Allow(string reason, Rule? rule) => new(true, reason, rule);
    public static Decision Block(string reason, Rule? rule) => new(false, reason, rule);
}
