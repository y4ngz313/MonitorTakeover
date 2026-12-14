using System.Collections.Generic;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// One <c>[Quota N]</c> section, or the <c>[Quotas 10 And Later]</c> reward for one quota, as the
    /// reward screen reads it, copied from the host's config.
    /// </summary>
    internal sealed class QuotaMilestoneSummary
    {
        internal int Quota;
        // What completing the quota does: whether its reward screen shows at all
        // (QuotaUnlockAnnouncementPolicy.ShowsRewardScreen) and whether it lists the lines below
        // (GrantsRewards).
        internal QuotaMode Mode;
        internal IReadOnlyList<string> Contracts;
        internal IReadOnlyList<string> ShipUpgrades;
        internal IReadOnlyList<string> Constellations;
        internal IReadOnlyList<string> Moons;
        internal IReadOnlyList<string> Suits;
        internal IReadOnlyList<string> StoreItems;
        internal string ForcedRouteName;
        internal QuotaRewardSpec Rewards;
    }
}
