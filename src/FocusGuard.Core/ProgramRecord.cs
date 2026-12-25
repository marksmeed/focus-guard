using System.Reflection;

namespace FocusGuard.Core;

/// <summary>Which build of FocusGuard is running, and when files that stay wrong are worth telling a parent about again.</summary>
public static class ProgramRecord
{
    /// <summary>
    /// Names one build. Two builds can share a version number (a test copy and the release after it), and a record of one's
    /// files must not be used to check the other's.
    /// </summary>
    public static string BuildOf(Assembly program)
    {
        var version = program.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? program.GetName().Version?.ToString();
        return $"{version} {program.ManifestModule.ModuleVersionId:N}";
    }

    /// <summary>Remembers the files that were reported but couldn't be put back, so the same news isn't sent all day.</summary>
    public sealed class Reported
    {
        /// <summary>For the same files, unchanged since they were reported.</summary>
        public static readonly TimeSpan AgainAfter = TimeSpan.FromHours(24);
        /// <summary>For anything else. A file that is still wrong by then is told then; one put back in between isn't told on its own.</summary>
        public static readonly TimeSpan Apart = TimeSpan.FromMinutes(30);
        private string? _last;
        private TimeSpan? _at;

        /// <summary>True when a parent should hear about these now.</summary>
        /// <param name="wrong">Each wrong file and its contents' hash, or null when it is missing or can't be read.</param>
        /// <param name="allPutBack">They are right again, so if the same thing happens later it is news.</param>
        /// <param name="now">From a steady timer, such as the time since Windows started.</param>
        public bool IsNews(IEnumerable<(string Path, string? Hash)> wrong, bool allPutBack, TimeSpan now)
        {
            var found = string.Join("\n", wrong.Select(f => $"{f.Path}|{f.Hash}").OrderBy(f => f, StringComparer.Ordinal));
            var news = _at is not { } at || now < at || now - at >= (found == _last ? AgainAfter : Apart);
            if (news) (_at, _last) = (now, found);
            if (allPutBack) _last = null;
            return news;
        }

        /// <summary>Every file is right.</summary>
        public void Clear() => _last = null;
    }
}
