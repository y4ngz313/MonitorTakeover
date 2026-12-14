using System.Globalization;
using System.Text;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class QuotaUnlockAnnouncementPolicy
    {
        internal static bool ShouldDispatch(
            int quota,
            int lastAnnouncedQuota,
            bool debugReplay)
        {
            return quota > 0 && (debugReplay || quota > lastAnnouncedQuota);
        }

        internal static bool ShouldPersist(bool debugReplay)
        {
            return !debugReplay;
        }

        internal static bool ShouldSuppressPresentation(
            int quota,
            int lastShownQuota,
            bool debugReplay)
        {
            return !debugReplay && quota == lastShownQuota;
        }

        /// <summary>
        /// Whether a completed quota may show a reward screen at all. With quota progression off it
        /// may, whatever its Mode, but the host pays no quota rewards and the line builder lists none
        /// of the section's lines, so only another mod's constellation lines can show; with it on,
        /// Nothing shows none, not even another mod's constellation lines. The section's own lines
        /// still need <see cref="QuotaModeEffects.GrantsRewards"/>.
        /// </summary>
        internal static bool ShowsRewardScreen(bool progressionEnabled, QuotaMode mode) =>
            !progressionEnabled || mode != QuotaMode.Nothing;

        /// <summary>
        /// The reward screen's title and the sub-line under it. With a Name: the Name without
        /// control characters, trimmed and in capitals, over <c>QUOTA N · NEW AUTHORIZATIONS</c>.
        /// Without one, or when that leaves nothing: <c>QUOTA N</c> over <c>NEW AUTHORIZATIONS</c>.
        /// The title is never cut here; the screen shrinks a long one and ends it with an ellipsis.
        /// </summary>
        internal static (string Title, string SubLine) Header(int quota, string name)
        {
            var clean = new StringBuilder(name?.Length ?? 0);
            foreach (char c in name ?? string.Empty)
            {
                if (!char.IsControl(c))
                    clean.Append(c);
            }

            string title = clean.ToString().Trim().ToUpperInvariant();
            string quotaText = "QUOTA " + quota.ToString(CultureInfo.InvariantCulture);
            return title.Length > 0
                ? (title, quotaText + " · NEW AUTHORIZATIONS")
                : (quotaText, "NEW AUTHORIZATIONS");
        }
    }
}
