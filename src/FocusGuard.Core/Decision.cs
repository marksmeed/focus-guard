namespace FocusGuard.Core;

public sealed record Decision(bool Allowed, string Reason, Rule? Rule, DateTimeOffset? NextAllowedAt = null)
{
    public static Decision Allow(string reason, Rule? rule) => new(true, reason, rule);
    public static Decision Block(string reason, Rule? rule, DateTimeOffset? next = null) => new(false, reason, rule, next);
}
