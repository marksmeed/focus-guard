namespace FocusGuard.Service;

public sealed record ServiceRoles(bool IsEnforcer)
{
    public const string EnforcerServiceName = "FocusGuard";
    public const string GuardServiceName = "FocusGuardGuard";

    public string ServiceName => IsEnforcer ? EnforcerServiceName : GuardServiceName;
    public string PartnerServiceName => IsEnforcer ? GuardServiceName : EnforcerServiceName;
    public string PartnerRoleArg => IsEnforcer ? "guard" : "enforcer";

    public static ServiceRoles Parse(string[] args)
    {
        var i = Array.IndexOf(args, "--role");
        var role = i >= 0 && i + 1 < args.Length ? args[i + 1] : "enforcer";
        return new ServiceRoles(!string.Equals(role, "guard", StringComparison.OrdinalIgnoreCase));
    }
}
