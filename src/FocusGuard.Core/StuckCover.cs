namespace FocusGuard.Core;

/// <summary>
/// Combines, for one person, the account hours with a blocked app that FocusGuard was stopped from closing. The hours and a
/// parent lock always win: a stuck app only takes away the "allowed" that the hours would otherwise give, and a parent's
/// short reprieve only puts that back. So the stuck reason can never shorten or lift an hours lock or a parent lock
/// (<see cref="PcLockReason"/>), and the reprieve can't either — it only removes the stuck app's own cover.
/// </summary>
public static class StuckCover
{
    /// <param name="hoursAllow">The account's own rules (hours, and no parent lock) allow the PC now. False under a parent lock.</param>
    /// <param name="byParent">A parent has locked the account by hand (so <paramref name="hoursAllow"/> is already false).</param>
    /// <param name="stuck">A blocked app is stuck open in this person's session.</param>
    /// <param name="reprieved">A parent has given this person the short reprieve from the stuck-app cover.</param>
    /// <returns>Whether the session is allowed once the stuck app is taken into account, and why it is covered when it is not.</returns>
    public static (bool Allowed, PcLockReason Reason) Combine(bool hoursAllow, bool byParent, bool stuck, bool reprieved)
    {
        var stuckNow = stuck && !reprieved;
        var allowed = hoursAllow && !stuckNow;
        // Stuck only when the stuck app is the reason it isn't allowed; otherwise the hours (or a parent) own it, so their
        // own warning and cover show, not the stuck one.
        var reason = stuckNow && hoursAllow ? PcLockReason.Stuck : byParent ? PcLockReason.Parent : PcLockReason.Hours;
        return (allowed, reason);
    }

    /// <summary>
    /// One person's whole look, in a single place the service and the tests both take: fold the stuck app into the hours
    /// (<see cref="Combine"/>), skip the one-minute warning when a stuck app was just reopened, start the app's name afresh on
    /// a fresh stick, run the lock tracker, and record the warning for next time. Keeping this here lets a test drive it with
    /// the account hours on AND off, which is where the joins between the pieces slipped before.
    /// </summary>
    /// <returns>The lock state from the tracker, why it is covered, and whether the session ended up allowed.</returns>
    public static (PcLockState State, PcLockReason Reason, bool Allowed) Look(
        PcLockTracker tracker, StuckWarnings warnings, string who, bool present,
        bool hoursAllow, bool byParent, bool stuck, bool reprieved, TimeSpan? endsIn, long now, long? coverSeen)
    {
        var (allowed, reason) = Combine(hoursAllow, byParent, stuck, reprieved);
        var isStuck = reason == PcLockReason.Stuck;
        // Skip the minute's warning only when a stuck app was closed and reopened within the last 30 minutes (not during one
        // episode, not when a reprieve ends). On a fresh stick, forget any hours notice so the app is still named (SC12).
        var skip = isStuck && warnings.SkipWarning(who, stuck, now);
        if (isStuck && !skip && warnings.JustStuck(who, stuck)) tracker.FreshNotice(who);
        var state = tracker.Check(who, present, allowed, endsIn, now, coverSeen, atOnce: byParent || skip);
        warnings.Note(who, stuck, isStuck && state.Step is PcLockStep.Warn or PcLockStep.Cover, now);
        return (state, reason, allowed);
    }
}
