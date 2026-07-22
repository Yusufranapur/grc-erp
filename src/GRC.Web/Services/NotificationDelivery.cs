using GRC.Domain.Entities;

namespace GRC.Web.Services;

/// <summary>What the push dispatcher should do with one notification, given the recipient's preferences.</summary>
public enum PushDecision
{
    Send,        // deliver now
    Suppress,    // never push (push off, or category muted) — mark handled so it isn't retried; still in the in-app bell
    DeferQuiet,  // inside quiet hours — DON'T mark handled; a later pass (after quiet hours) will push it
}

public static class NotificationDelivery
{
    /// <param name="pref">The user's row, or null for the permissive defaults (push on, nothing muted).</param>
    /// <param name="category">The notification's category (from <see cref="NotificationCategories.Of"/>).</param>
    /// <param name="localNow">Current time in the user's display zone (Kuwait) — quiet hours are local.</param>
    public static PushDecision Decide(NotificationPreference? pref, string category, DateTime localNow)
    {
        if (pref is null) return PushDecision.Send;
        if (!pref.PushEnabled) return PushDecision.Suppress;
        if (IsMuted(pref.MutedCategories, category)) return PushDecision.Suppress;
        if (pref.QuietHoursEnabled && InQuietHours(pref.QuietStartMinutes, pref.QuietEndMinutes, localNow))
            return PushDecision.DeferQuiet;
        return PushDecision.Send;
    }

    public static bool IsMuted(string? mutedCsv, string category)
    {
        if (string.IsNullOrWhiteSpace(mutedCsv)) return false;
        foreach (var part in mutedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (string.Equals(part, category, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>True when localNow falls in [start,end) minutes-of-day. Handles the overnight wrap
    /// (e.g. 22:00 → 07:00) where start > end.</summary>
    public static bool InQuietHours(int startMin, int endMin, DateTime localNow)
    {
        var now = localNow.Hour * 60 + localNow.Minute;
        if (startMin == endMin) return false;          // zero-length window = off
        return startMin < endMin
            ? now >= startMin && now < endMin          // same-day window
            : now >= startMin || now < endMin;         // wraps past midnight
    }
}
