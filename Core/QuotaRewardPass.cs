using System;
using System.Collections.Generic;
using Y4NGZCore.Modules.Quota;
using Y4NGZCore.Modules.ShipSystems;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// One <c>[Quota N]</c> section's payouts, or the <c>[Quotas 10 And Later]</c> payouts (see
    /// <see cref="QuotaRewardPass.FirstRepeatingQuota"/>), as the reward pass, the retry gate and the
    /// reward screen read them. The two lists are never null.
    /// </summary>
    internal readonly struct QuotaRewardSpec
    {
        internal readonly int Quota;
        internal readonly int Credits;
        internal readonly float Fuel;
        internal readonly int Tokens;
        private readonly IReadOnlyList<QuotaItemGrant> _items;
        private readonly IReadOnlyList<string> _upgrades;

        internal QuotaRewardSpec(
            int quota, int credits, float fuel, int tokens,
            IReadOnlyList<QuotaItemGrant> items, IReadOnlyList<string> upgrades)
        {
            Quota = quota;
            Credits = credits;
            Fuel = fuel;
            Tokens = tokens;
            _items = items ?? Array.Empty<QuotaItemGrant>();
            _upgrades = upgrades ?? Array.Empty<string>();
        }

        internal IReadOnlyList<QuotaItemGrant> Items => _items ?? Array.Empty<QuotaItemGrant>();
        internal IReadOnlyList<string> Upgrades => _upgrades ?? Array.Empty<string>();

        /// <summary>True when every amount is 0 or below and both lists are empty.</summary>
        internal bool PaysNothing =>
            Credits <= 0 && Fuel <= 0f && Tokens <= 0 && Items.Count == 0 && Upgrades.Count == 0;
    }

    /// <summary>
    /// Which reward kinds something installed can pay right now, on the host. A reward is retried
    /// and listed on the reward screen only when its kind is payable.
    /// </summary>
    internal readonly struct QuotaRewardPayability
    {
        internal readonly bool Credits;
        internal readonly bool Fuel;
        internal readonly bool Items;
        internal readonly bool Upgrades;
        internal readonly bool Tokens;

        internal QuotaRewardPayability(bool credits, bool fuel, bool items, bool upgrades, bool tokens)
        {
            Credits = credits;
            Fuel = fuel;
            Items = items;
            Upgrades = upgrades;
            Tokens = tokens;
        }

        internal static QuotaRewardPayability Current() => new QuotaRewardPayability(
            QuotaRewardBroker.IsProviderAvailable(QuotaRewardKinds.Credits),
            QuotaRewardBroker.IsProviderAvailable(QuotaRewardKinds.ShipFuel) && ShipSystemsServices.IsFuelSystemEnabled,
            QuotaRewardBroker.IsProviderAvailable(QuotaRewardKinds.NextLandingItem),
            QuotaRewardBroker.IsProviderAvailable(QuotaRewardKinds.ShipUpgrade),
            QuotaProgressionApi.IsTokenGrantCapabilityAvailable);
    }

    /// <summary>
    /// The host's quota reward pass over the progression ledger, the retry gate that decides
    /// whether the pass runs between rollovers, and the late-join token replay. Engine-free: the
    /// caller loads and saves the ledger and passes the sections whose Mode grants rewards,
    /// sorted by quota. A spec below <see cref="FirstRepeatingQuota"/> covers its own quota once
    /// it is completed; a spec at or above it is the repeating reward and covers every completed
    /// quota from its own up to <see cref="MaxRepeatingQuota"/>, each under that quota's ledger ids.
    /// </summary>
    internal static class QuotaRewardPass
    {
        /// <summary>
        /// The first quota the <c>[Quotas 10 And Later]</c> reward pays for. The <c>[Quota N]</c>
        /// sections are the quotas below it.
        /// </summary>
        internal const int FirstRepeatingQuota = 10;

        /// <summary>
        /// The last quota the repeating reward pays for, so one pass visits at most 991 quotas
        /// (10 to 1000) whatever the completed count. The registry warns once per save past it.
        /// </summary>
        internal const int MaxRepeatingQuota = 1000;

        /// <summary>The ledger kind for group credits, identical to the Y4NGZCore kind.</summary>
        internal const string CreditsLedgerKind = "credits";

        /// <summary>
        /// The ledger kind for ship fuel.
        ///
        /// <para><b>This is deliberately not the same string as the Y4NGZCore reward kind, and
        /// must not become one.</b> The ledger writes <c>q3:fuel</c> into the save under
        /// <c>Y4NGZCompany.QuotaProgressionLedger.v1</c>, and every existing save, every
        /// deferred marker and the fuel heal marker's fuel detector match that exact literal.
        /// Y4NGZCore names the same reward <c>ship_fuel</c> so a future facility-generator fuel
        /// cannot collide with it. Renaming either to match the other orphans one side; the
        /// mapping lives here, in one place, instead.</para>
        /// </summary>
        internal const string FuelLedgerKind = "fuel";

        /// <summary>The ledger kind for Y4NGZUpgrades tokens.</summary>
        internal const string TokensLedgerKind = "tokens";

        /// <summary>
        /// Tokens per player that <paramref name="spec"/> owes or replays for
        /// <paramref name="quota"/>. A <c>[Quota N]</c> section set to 0 tokens whose ledger
        /// already holds a token entry for its quota still owes the per-player grant every section
        /// had before the schema v4 conversion moved it to credits: that entry records a reward the
        /// crew earned under the old value, and a player who typed 0 by hand is treated the same
        /// way. The repeating reward never had that grant, so from
        /// <see cref="FirstRepeatingQuota"/> on 0 tokens owes nothing.
        /// </summary>
        internal static int TokensOwedBy(ICollection<string> ledger, QuotaRewardSpec spec, int quota)
        {
            if (spec.Tokens > 0) return spec.Tokens;
            if (ledger == null || quota >= FirstRepeatingQuota) return 0;
            string id = QuotaRewardLedger.RewardId(quota, TokensLedgerKind);
            return ledger.Contains(id) || ledger.Contains(QuotaRewardLedger.DeferredId(id))
                ? MonitorTakeoverConfigSchemaMigration.LegacyQuotaTokensPerPlayer
                : 0;
        }

        /// <summary>
        /// The last quota <paramref name="spec"/> covers at <paramref name="completedQuota"/>, below
        /// <c>spec.Quota</c> when it covers none. A loop from <c>spec.Quota</c> up to it never
        /// overflows: it is at most <see cref="MaxRepeatingQuota"/>, or <c>spec.Quota</c> itself
        /// below <see cref="FirstRepeatingQuota"/>.
        /// </summary>
        private static int LastCoveredQuota(QuotaRewardSpec spec, int completedQuota)
        {
            if (spec.Quota >= FirstRepeatingQuota) return Math.Min(completedQuota, MaxRepeatingQuota);
            return spec.Quota <= completedQuota ? spec.Quota : int.MinValue;
        }

        /// <summary>
        /// Offers every owed reward of every quota the specs in <paramref name="specs"/> cover at
        /// <paramref name="completedQuota"/>, in list order and then quota order. Each reward is
        /// paid at most once; one that cannot be paid keeps its deferred marker. Only state
        /// transitions reach <paramref name="logInfo"/>, because the retry pass repeats this every
        /// few seconds while a reward stays owed. Returns whether the ledger changed and therefore
        /// needs saving.
        /// </summary>
        internal static bool Apply(
            ICollection<string> ledger,
            IReadOnlyList<QuotaRewardSpec> specs,
            int completedQuota,
            Action<string> logInfo)
        {
            if (ledger == null || specs == null) return false;
            bool changed = false;
            for (int index = 0; index < specs.Count; index++)
            {
                QuotaRewardSpec spec = specs[index];
                int last = LastCoveredQuota(spec, completedQuota);
                for (int quota = spec.Quota; quota <= last; quota++)
                    changed |= ApplyQuota(ledger, spec, quota, logInfo);
            }
            return changed;
        }

        private static bool ApplyQuota(ICollection<string> ledger, QuotaRewardSpec spec, int quota, Action<string> logInfo)
        {
            // Core owns the host purse; an unavailable Terminal leaves the existing
            // qN:credits action owed until a later reward pass can pay it.
            bool changed = ApplyBrokered(ledger, quota, CreditsLedgerKind, QuotaRewardKinds.Credits, spec.Credits, logInfo);

            // Ship fuel is Ship Systems'. Offering it through the broker is what keeps the
            // three outcomes distinguishable: a full tank answers NoHeadroom and a
            // switched-off fuel system answers Deferred, and neither consumes the ledger
            // action; only fuel that actually landed does.
            changed |= ApplyBrokered(ledger, quota, FuelLedgerKind, QuotaRewardKinds.ShipFuel, spec.Fuel, logInfo);

            // Target names stay intact for providers; the ledger owns their ids and retries.
            if (spec.Items.Count > 0 || spec.Upgrades.Count > 0)
            {
                QuotaRewardLedger.OfferMilestoneGrants(
                    ledger, quota, ItemPairs(spec.Items), spec.Upgrades, out bool grantsChanged);
                changed |= grantsChanged;
            }

            // Tokens stay reflection-based: the provider is the separately shipped
            // Y4NGZUpgrades mod, which talks to QuotaProgressionApi's versioned handshake
            // and knows nothing about Y4NGZCore.
            changed |= ApplyTokens(ledger, spec, quota, logInfo);
            return changed;
        }

        /// <summary>
        /// The reward the host retry should pay now, or null when none. A reward qualifies when it
        /// is owed (a spec in <paramref name="specs"/> covers its completed quota, its amount is
        /// above 0 and it is not paid), its kind is payable, and either the optional-reward retry
        /// is on or the reward already carries a deferred marker. The key only decides whether a
        /// reward the pass never tried is tried between rollovers; a marker for a reward that is
        /// not owed keeps nothing alive.
        /// </summary>
        internal static string RetryTarget(
            bool progressionEnabled,
            bool retryEnabled,
            ICollection<string> ledger,
            IReadOnlyList<QuotaRewardSpec> specs,
            int completedQuota,
            QuotaRewardPayability payable)
        {
            if (!progressionEnabled || completedQuota < 1 || ledger == null || specs == null) return null;
            for (int index = 0; index < specs.Count; index++)
            {
                QuotaRewardSpec spec = specs[index];
                int last = LastCoveredQuota(spec, completedQuota);
                for (int quota = spec.Quota; quota <= last; quota++)
                {
                    string id = RetryTargetOf(ledger, spec, quota, retryEnabled, payable);
                    if (id != null) return id;
                }
            }
            return null;
        }

        private static string RetryTargetOf(
            ICollection<string> ledger, QuotaRewardSpec spec, int quota, bool retryEnabled, QuotaRewardPayability payable)
        {
            string id;

            if (spec.Credits > 0 && payable.Credits &&
                (id = Retryable(ledger, QuotaRewardLedger.RewardId(quota, CreditsLedgerKind), retryEnabled)) != null)
                return id;

            if (spec.Fuel > 0f && payable.Fuel &&
                (id = Retryable(ledger, QuotaRewardLedger.RewardId(quota, FuelLedgerKind), retryEnabled)) != null)
                return id;

            if (payable.Items)
            {
                IReadOnlyList<QuotaItemGrant> items = spec.Items;
                for (int item = 0; item < items.Count; item++)
                {
                    if (items[item].Count < 1) continue;
                    id = Retryable(ledger, QuotaRewardLedger.RewardId(quota, QuotaRewardLedger.ItemLedgerKind, items[item].Name), retryEnabled);
                    if (id != null) return id;
                }
            }

            if (payable.Upgrades)
            {
                IReadOnlyList<string> upgrades = spec.Upgrades;
                for (int upgrade = 0; upgrade < upgrades.Count; upgrade++)
                {
                    id = Retryable(ledger, QuotaRewardLedger.RewardId(quota, QuotaRewardLedger.UpgradeLedgerKind, upgrades[upgrade]), retryEnabled);
                    if (id != null) return id;
                }
            }

            if (payable.Tokens && TokensOwedBy(ledger, spec, quota) > 0 &&
                (id = Retryable(ledger, QuotaRewardLedger.RewardId(quota, TokensLedgerKind), retryEnabled)) != null)
                return id;
            return null;
        }

        /// <summary>
        /// Re-sends every token reward the ledger records as paid for a quota the specs cover, as a
        /// replay, so a player who joined after it landed receives it too. Returns how many the
        /// handler accepted.
        /// </summary>
        internal static int ReplayPaidTokens(
            ICollection<string> ledger, IReadOnlyList<QuotaRewardSpec> specs, int completedQuota)
        {
            if (ledger == null || specs == null) return 0;
            int replayed = 0;
            for (int index = 0; index < specs.Count; index++)
            {
                QuotaRewardSpec spec = specs[index];
                int last = LastCoveredQuota(spec, completedQuota);
                for (int quota = spec.Quota; quota <= last; quota++)
                {
                    int tokens = TokensOwedBy(ledger, spec, quota);
                    if (tokens <= 0) continue;
                    string tokenId = QuotaRewardLedger.RewardId(quota, TokensLedgerKind);
                    // Only rewards the ledger records as paid are replayed; a deferred
                    // reward is still owed and is handled by the normal reward pass.
                    if (!QuotaRewardLedger.IsPaid(ledger, tokenId)) continue;
                    if (QuotaProgressionApi.TryGrantTokens(new QuotaTokenGrantRequest(quota, tokens, tokenId, true)))
                        replayed++;
                }
            }
            return replayed;
        }

        private static string Retryable(ICollection<string> ledger, string rewardId, bool retryEnabled) =>
            !QuotaRewardLedger.IsPaid(ledger, rewardId)
            && (retryEnabled || ledger.Contains(QuotaRewardLedger.DeferredId(rewardId)))
                ? rewardId
                : null;

        private static IEnumerable<KeyValuePair<string, int>> ItemPairs(IReadOnlyList<QuotaItemGrant> items)
        {
            for (int index = 0; index < items.Count; index++)
                yield return new KeyValuePair<string, int>(items[index].Name, items[index].Count);
        }

        // The ledger action id keeps the save's ledgerKind; only the offer uses coreRewardKind, so
        // a save written by an older build reads the same ids. The ledger rule is
        // QuotaRewardLedger's, never an enum comparison here.
        private static bool ApplyBrokered(
            ICollection<string> ledger,
            int quota,
            string ledgerKind,
            string coreRewardKind,
            float amount,
            Action<string> logInfo)
        {
            QuotaRewardOutcome outcome = QuotaRewardLedger.ApplyBrokered(
                ledger, quota, ledgerKind, coreRewardKind, amount,
                out bool wasDeferred, out QuotaRewardResult observed, out bool ledgerChanged);
            if (outcome == QuotaRewardOutcome.Deferred && !wasDeferred)
                logInfo?.Invoke($"Quota {quota} {ledgerKind} reward is owed but nothing could be granted yet ({observed}); it stays owed.");
            else if (outcome == QuotaRewardOutcome.Granted && wasDeferred)
                logInfo?.Invoke($"Deferred quota {quota} {ledgerKind} reward granted.");
            return ledgerChanged;
        }

        private static bool ApplyTokens(ICollection<string> ledger, QuotaRewardSpec spec, int quota, Action<string> logInfo)
        {
            int amount = TokensOwedBy(ledger, spec, quota);
            if (amount <= 0) return false;
            string id = QuotaRewardLedger.RewardId(quota, TokensLedgerKind);
            bool wasDeferred = QuotaRewardLedger.IsDeferred(ledger, id);
            QuotaRewardOutcome outcome = QuotaRewardLedger.Apply(
                ledger, id, amount, QuotaProgressionApi.IsTokenGrantCapabilityAvailable,
                _ => QuotaProgressionApi.TryGrantTokens(new QuotaTokenGrantRequest(quota, amount, id)),
                out bool ledgerChanged);
            if (outcome == QuotaRewardOutcome.Deferred && !wasDeferred)
                logInfo?.Invoke($"Quota {quota} {TokensLedgerKind} reward is owed but nothing could be granted yet; it stays owed.");
            else if (outcome == QuotaRewardOutcome.Granted && wasDeferred)
                logInfo?.Invoke($"Deferred quota {quota} {TokensLedgerKind} reward granted.");
            return ledgerChanged;
        }
    }
}
