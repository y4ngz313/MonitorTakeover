using System.Collections.Generic;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// The Employee File's NEXT UNLOCK and NEXT GRANT lines: the reward screen's own lines for the next quota, split
    /// into what completing it unlocks and what it grants, as the reward screen groups them. Engine-free.
    /// </summary>
    internal static class QuotaStatusLines
    {
        /// <summary>
        /// Appends <see cref="QuotaRewardScreenLines.Build"/>'s lines for <paramref name="quota"/> to
        /// <paramref name="unlocks"/> and <paramref name="grants"/> through <see cref="Split"/>.
        /// </summary>
        internal static void NextLines(
            int quota,
            QuotaMilestoneSummary summary,
            bool progressionEnabled,
            QuotaRewardPayability payable,
            string forcedRoutePlanet,
            List<string> unlocks,
            List<string> grants)
        {
            // The quota has not completed, so there is no owned-upgrade marker to consult: a FREE UPGRADE the ship
            // already owns is still listed here, and the completion skips it.
            Split(QuotaRewardScreenLines.Build(quota, summary, progressionEnabled, payable, forcedRoutePlanet, null), unlocks, grants);
        }

        /// <summary>
        /// Appends each line's text, in screen order, to <paramref name="grants"/> when
        /// <see cref="QuotaRewardScreen.IsGranted"/> puts its kind in the reward screen's GRANTED group and to
        /// <paramref name="unlocks"/> otherwise, so every kind, a new one included, lands in the group the reward
        /// screen shows it in.
        /// </summary>
        internal static void Split(IReadOnlyList<QuotaRewardScreenLine> lines, List<string> unlocks, List<string> grants)
        {
            foreach (QuotaRewardScreenLine line in lines)
                (QuotaRewardScreen.IsGranted(line.Kind) ? grants : unlocks).Add(line.Text);
        }
    }
}
