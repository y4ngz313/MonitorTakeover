using System;
using System.Collections.Generic;
using Y4NGZCompany.Core;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>What a reward-screen line announces.</summary>
    internal enum QuotaRewardLineKind
    {
        ForcedRoute,
        Contract,
        ShipUpgradeUnlock,
        Constellation,
        Moon,
        Suit,
        StoreItem,
        FreeUpgrade,
        NextLandingItem,
        Tokens,
        Credits,
        Fuel
    }

    internal readonly struct QuotaRewardScreenLine
    {
        internal readonly QuotaRewardLineKind Kind;
        internal readonly string Text;

        internal QuotaRewardScreenLine(QuotaRewardLineKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }
    }

    /// <summary>
    /// The host's reward-screen lines for a completed quota, in screen order. Engine-free: the
    /// caller resolves the forced-route moon and passes what is payable now, so a reward nothing
    /// installed can pay is not listed.
    /// </summary>
    internal static class QuotaRewardScreenLines
    {
        /// <summary>
        /// Lines for <paramref name="quota"/>. Empty when its Mode shows no reward screen. The
        /// section's own lines need quota progression on and a Mode that grants rewards; another
        /// mod's constellations unlocked at exactly this quota show either way.
        /// <paramref name="forcedRoutePlanet"/> is the resolved moon of the section's ForceRoute,
        /// empty when it has none or it names no installed moon. A free upgrade
        /// <paramref name="upgradeOwned"/> answers true for (the ship already owned it) is left
        /// out; null leaves every free upgrade in.
        /// </summary>
        internal static IReadOnlyList<QuotaRewardScreenLine> Build(
            int quota,
            QuotaMilestoneSummary summary,
            bool progressionEnabled,
            QuotaRewardPayability payable,
            string forcedRoutePlanet,
            Func<string, bool> upgradeOwned)
        {
            if (summary != null && !QuotaUnlockAnnouncementPolicy.ShowsRewardScreen(progressionEnabled, summary.Mode))
                return Array.Empty<QuotaRewardScreenLine>();
            var lines = new List<QuotaRewardScreenLine>();
            bool sectionLines = summary != null && progressionEnabled && summary.Mode.GrantsRewards();
            var constellations = new List<string>();
            var seenConstellations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (sectionLines)
            {
                // The forced route comes first and is pinned, so the screen's row budget never hides it.
                if (!string.IsNullOrEmpty(forcedRoutePlanet))
                    lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.ForcedRoute, "FORCED ROUTE · " + DisplayName(forcedRoutePlanet)));
                AddNamed(lines, QuotaRewardLineKind.Contract, "CONTRACT · ", summary.Contracts);
                AddNamed(lines, QuotaRewardLineKind.ShipUpgradeUnlock, "SHIP UPGRADE · ", summary.ShipUpgrades);
                if (summary.Constellations != null)
                {
                    foreach (string name in summary.Constellations)
                    {
                        if (seenConstellations.Add(name)) constellations.Add(name);
                    }
                }
            }

            // LethalMoonUnlocks fallback rules: constellations newly unlocked at
            // exactly this quota (not covered by the Company config list).
            try
            {
                // The source is cumulative by contract, so the "newly unlocked at this quota"
                // set is the difference between two reads. Asking for a delta instead would
                // push this subtraction into the provider, which does not know which quota is
                // being announced.
                var before = new HashSet<string>(
                    ExternalQuotaUnlocks.GetUnlockedAtQuota(QuotaUnlockCategories.Constellation, quota - 1));
                foreach (string name in ExternalQuotaUnlocks.GetUnlockedAtQuota(QuotaUnlockCategories.Constellation, quota))
                {
                    if (!before.Contains(name) && seenConstellations.Add(name)) constellations.Add(name);
                }
            }
            catch
            {
                // ExternalQuotaUnlocks already warns once about a throwing source; the other lines still show.
            }

            AddNamed(lines, QuotaRewardLineKind.Constellation, "CONSTELLATION · ", constellations);

            if (sectionLines)
            {
                // Moons read as the terminal shows them, minus vanilla's numeric prefix.
                if (summary.Moons != null)
                {
                    foreach (string name in summary.Moons)
                        lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.Moon, "MOON · " + DisplayName(TakeoverRouteLock.MoonKey(name))));
                }
                AddNamed(lines, QuotaRewardLineKind.Suit, "SUIT · ", summary.Suits);
                AddNamed(lines, QuotaRewardLineKind.StoreItem, "STORE · ", summary.StoreItems);
                QuotaRewardSpec rewards = summary.Rewards;
                if (payable.Upgrades)
                    AddNamed(lines, QuotaRewardLineKind.FreeUpgrade, "FREE UPGRADE · ", rewards.Upgrades, upgradeOwned);
                if (payable.Items)
                {
                    foreach (QuotaItemGrant item in rewards.Items)
                        lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.NextLandingItem, $"NEXT LANDING · {DisplayName(item.Name)} x{item.Count}"));
                }
                if (rewards.Tokens > 0 && payable.Tokens)
                    lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.Tokens, $"+{rewards.Tokens} TOKENS PER PLAYER"));
                if (rewards.Credits > 0 && payable.Credits)
                    lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.Credits, $"+{rewards.Credits} CREDITS"));
                if (rewards.Fuel > 0f && payable.Fuel)
                    lines.Add(new QuotaRewardScreenLine(QuotaRewardLineKind.Fuel, $"+{rewards.Fuel:0} FUEL"));
            }

            return lines;
        }

        // A space before each capital that follows a lower-case letter, then capitals:
        // "WiderShip" -> "WIDER SHIP"; "Pro-flashlight" -> "PRO-FLASHLIGHT".
        internal static string DisplayName(string raw)
        {
            raw = (raw ?? string.Empty).Trim();
            var chars = new List<char>(raw.Length + 8);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(raw[i - 1])) chars.Add(' ');
                chars.Add(c);
            }
            return new string(chars.ToArray()).ToUpperInvariant();
        }

        // One line per name, leaving out each name that leaveOut answers true for.
        private static void AddNamed(
            List<QuotaRewardScreenLine> lines, QuotaRewardLineKind kind, string label, IReadOnlyList<string> names,
            Func<string, bool> leaveOut = null)
        {
            if (names == null) return;
            foreach (string name in names)
            {
                if (leaveOut == null || !leaveOut(name))
                    lines.Add(new QuotaRewardScreenLine(kind, label + DisplayName(name)));
            }
        }
    }
}
