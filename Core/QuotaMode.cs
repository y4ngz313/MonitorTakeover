namespace Y4NGZCompany.Core
{
    /// <summary>What a completed quota does: <c>[Quota N] Mode</c>.</summary>
    internal enum QuotaMode
    {
        /// <summary>The takeover plays and the reward screen grants the rewards.</summary>
        TakeoverAndRewards,

        /// <summary>The rewards and the reward screen, no takeover.</summary>
        RewardsOnly,

        /// <summary>The takeover, no rewards.</summary>
        TakeoverOnly,

        /// <summary>Neither the takeover nor the rewards.</summary>
        Nothing,
    }

    /// <summary>
    /// What each <see cref="QuotaMode"/> turns on. Unity-free and BepInEx-free, so the headless
    /// suites check the same answers the game reads.
    /// </summary>
    internal static class QuotaModeEffects
    {
        /// <summary>Whether the monitor takeover plays for a quota with this Mode.</summary>
        internal static bool PlaysTakeover(this QuotaMode mode) =>
            mode == QuotaMode.TakeoverAndRewards || mode == QuotaMode.TakeoverOnly;

        /// <summary>
        /// Whether the quota's section grants and unlocks: credits, tokens (and their late-join
        /// replay), fuel, the six Unlock* gates, DeadlineDays, ForceRoute, GrantItems,
        /// GrantShipUpgrade, and the section's own reward-screen lines.
        /// </summary>
        internal static bool GrantsRewards(this QuotaMode mode) =>
            mode == QuotaMode.TakeoverAndRewards || mode == QuotaMode.RewardsOnly;

        /// <summary>
        /// Whether the takeover uses the section's own Dialogue, DialogueFile and Media, and its
        /// dialogue joins the RandomizeDialogue pool: in TakeoverAndRewards, RewardsOnly and
        /// TakeoverOnly. Nothing does not.
        /// </summary>
        internal static bool UsesQuotaDialogueAndMedia(this QuotaMode mode) => mode != QuotaMode.Nothing;

        /// <summary>
        /// The host's takeover decision for a completed quota. With quota progression off the
        /// Mode is not read and the takeover plays, as it does for a quota without a section.
        /// </summary>
        internal static bool HostPlaysTakeover(bool progressionEnabled, bool hasSection, QuotaMode mode) =>
            !progressionEnabled || !hasSection || mode.PlaysTakeover();
    }
}
