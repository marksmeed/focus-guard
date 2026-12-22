namespace FocusGuard.Core;

/// <summary>Which copy of the settings FocusGuard starts with. The file is the ordinary one; two more are kept in the registry.</summary>
public static class SettingsCopies
{
    /// <param name="Config">The settings to use, or null when there are none.</param>
    /// <param name="FileMissing">The file was gone or unreadable, so a copy is used.</param>
    /// <param name="FileChanged">The file is in neither copy, so someone else changed it and a copy is used.</param>
    public readonly record struct Choice(LimiterConfig? Config, bool FileMissing = false, bool FileChanged = false);

    /// <summary>
    /// The file, as long as one copy agrees with it (an older version keeps only the first copy up to date). Otherwise
    /// the spare, then the first copy. A copy without a parent PIN doesn't count: none is saved until there is one.
    /// </summary>
    public static Choice Choose(LimiterConfig? file, LimiterConfig? first, LimiterConfig? spare)
    {
        var copies = new[] { spare, first }.OfType<LimiterConfig>().Where(c => c.ParentPin is not null).ToList();
        if (copies.Count == 0) return new(file);
        if (file is null) return new(copies[0], FileMissing: true);
        var text = Store.ToJson(file);
        return copies.Any(c => Store.ToJson(c) == text) ? new(file) : new(copies[0], FileChanged: true);
    }
}
