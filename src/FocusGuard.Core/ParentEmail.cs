namespace FocusGuard.Core;

/// <summary>The parent's email address for PIN-reset codes: a light format check, and a masked form that is safe to show.</summary>
public static class ParentEmail
{
    public static bool LooksValid(string s)
    {
        var at = s.IndexOf('@');
        return at > 0 && at == s.LastIndexOf('@') && s.IndexOf('.', at) > at + 1 && !s.EndsWith('.')
            && !s.Any(char.IsWhiteSpace) && s.Length <= 254;
    }

    /// <summary>"m*****@example.com": enough for the parent to recognise it, without showing it to anyone who opens the tray.</summary>
    public static string Mask(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        return email[0] + new string('*', Math.Clamp(at - 1, 3, 8)) + email[at..];
    }
}
