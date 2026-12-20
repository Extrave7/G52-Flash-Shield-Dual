using System;

namespace FlashShield.Plugin;

internal enum FlashGroup { Scav, Pmc, Special }
internal enum FlashReaction { Sweep, Freeze, Coast, RunAndFire, Panic, Flee }

internal static class FlashResponse
{
    // These hints select a reaction only. Unknown roles still receive the full effect.
    internal static FlashGroup Group(string? role, bool contractor, bool special)
    {
        string name=role?.ToLowerInvariant() ?? "";
        if (name is "pmcusec" or "pmcbear" or "usec" or "bear") return FlashGroup.Pmc;
        if (name is "assault" or "assaultgroup" or "marksman" or "cursedassault" or "crazyassaultevent")
            return FlashGroup.Scav;
        if (special || name.Contains("boss") || name.Contains("follower") || name.Contains("guard") ||
            name.StartsWith("infected",StringComparison.Ordinal) || name is "pmcbot" or "exusec" or "sectantwarrior" or "sectantpriest")
            return FlashGroup.Special;
        if (name.Contains("scav")) return FlashGroup.Scav;
        if (name.Contains("pmc") || contractor) return FlashGroup.Pmc;
        return FlashGroup.Special;
    }

    internal static float Duration(FlashGroup group, bool goggles, float scavSeconds, float otherSeconds, float multiplier) =>
        (group==FlashGroup.Scav ? scavSeconds : otherSeconds)*(goggles ? multiplier : 1);

    internal static FlashReaction Choose(FlashGroup group, double roll, float freezePercent,
        float coast, float runAndFire, float panic, float flee)
    {
        if (group==FlashGroup.Pmc && roll*100<freezePercent) return FlashReaction.Freeze;
        if (group!=FlashGroup.Scav) return FlashReaction.Sweep;
        double total=(double)coast+runAndFire+panic+flee;
        if (total<=0) return FlashReaction.Coast;
        double pick=roll*total;
        if (pick<coast) return FlashReaction.Coast;
        pick-=coast;
        if (pick<runAndFire) return FlashReaction.RunAndFire;
        return pick-runAndFire<panic ? FlashReaction.Panic : FlashReaction.Flee;
    }
}
