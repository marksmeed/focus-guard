using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// What the startup check does. It runs apart from FocusGuard's two services, from a second copy of the program, and
/// puts FocusGuard back when it was removed or turned off without the parent PIN.
/// </summary>
public static class Recovery
{
    public enum Settings
    {
        /// <summary>A parent's settings are on this PC and nobody has allowed FocusGuard to be removed.</summary>
        Kept,
        /// <summary>A parent typed the PIN so that FocusGuard could be removed.</summary>
        RemovalAllowed,
        /// <summary>There are none, so there is nothing to look after.</summary>
        None,
        /// <summary>They are there but can't be read just now.</summary>
        Unreadable,
    }

    public enum Step { Nothing, Wait, PutBack, RemoveItself }

    /// <summary>What the startup check finds on the PC.</summary>
    /// <param name="Running">The service that does the blocking is running.</param>
    /// <param name="Starting">Windows is starting that service.</param>
    /// <param name="AnyService">At least one of the two services is still set up.</param>
    /// <param name="Broken">It can't start by itself: a service is missing or turned off, or the program is gone.</param>
    /// <param name="Paused">A parent has paused FocusGuard with the PIN, or an update is being installed.</param>
    public readonly record struct Found(bool Running, bool Starting, bool AnyService, bool Broken, bool Paused, Settings Settings);

    /// <summary>Long enough to be sure it isn't a moment in between.</summary>
    public static readonly TimeSpan BrokenWait = TimeSpan.FromSeconds(10);
    /// <summary>Longer than Windows needs to start the services on a slow PC.</summary>
    public static readonly TimeSpan StoppedWait = TimeSpan.FromMinutes(2);

    public static Step Decide(Found found, TimeSpan watched)
    {
        if (found.Running || found.Settings == Settings.Unreadable) return Step.Nothing;
        // Every uninstaller deletes the services. One still there after the pause means FocusGuard wasn't removed.
        var stayed = found.Settings == Settings.RemovalAllowed && found.AnyService && !found.Paused;
        if (found.Settings != Settings.Kept && !stayed) return found.AnyService ? Step.Nothing : Step.RemoveItself;
        if (found.Paused) return Step.Nothing;
        if (found.Starting) return Step.Wait;
        return watched >= (found.Broken ? BrokenWait : StoppedWait) ? Step.PutBack : Step.Wait;
    }

    /// <summary>
    /// Whether the saved state says FocusGuard is paused, going by FocusGuard's own time when the PC's clock is wrong. A pause never lasts longer than two hours, so a later end
    /// isn't one FocusGuard set.
    /// </summary>
    public static bool IsPaused(LimiterState? state, DateTimeOffset pcTime)
    {
        if (state?.MaintenanceUntil is not { } until) return false;
        var now = pcTime.AddSeconds(state.ClockCorrectionSeconds);
        return until > now && until <= now.AddHours(2).AddMinutes(5);
    }

    /// <summary>Left by the startup check for the service, which tells the parent once it is running again.</summary>
    public sealed record Note(DateTimeOffset At, bool Files, bool Services)
    {
        /// <summary>Adds what an earlier try put back, when FocusGuard didn't start after it.</summary>
        public Note With(Note? earlier) =>
            earlier is null ? this : new(earlier.At, Files || earlier.Files, Services || earlier.Services);

        public string Text() => (Files, Services) switch
        {
            (true, true) => "FocusCollie was removed from this PC without the parent PIN. The startup check put it back.",
            (true, false) => "FocusCollie's program files were deleted or changed, so it couldn't start. The startup check put them back.",
            (false, true) => "FocusCollie's Windows services were removed or turned off. The startup check put them back.",
            _ => "FocusCollie wasn't running. The startup check started it again.",
        };

        public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this));

        public static Note? Load(string path)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<Note>(File.ReadAllText(path)) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }
}
