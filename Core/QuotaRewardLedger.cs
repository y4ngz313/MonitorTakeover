using System;
using System.Collections.Generic;
using System.Linq;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.Core
{
    internal enum QuotaRewardOutcome
    {
        /// <summary>Nothing to do: the milestone grants none of this reward kind.</summary>
        NotConfigured,
        /// <summary>The ledger already records this reward as paid; nothing was granted again.</summary>
        AlreadyPaid,
        /// <summary>The reward landed and the ledger now records it as paid.</summary>
        Granted,
        /// <summary>Nothing was granted, so the reward stays owed and is retried later.</summary>
        Deferred
    }

    /// <summary>
    /// Ledger policy for one-shot quota milestone rewards. A reward id is only ever written as
    /// paid when the grant actually delivered something, or for a free ship upgrade the ship
    /// already owns; a grant that delivered nothing (no provider, no fuel headroom, no terminal)
    /// is recorded in a distinct deferred state and stays owed. An upgrade paid because the ship
    /// owned it also gets an owned marker beside its paid token, so the reward screen leaves it
    /// off. Every entry is a plain ledger token, so an older build reading a ledger that contains
    /// deferred or owned markers simply ignores them: a deferred reward still reads as unpaid,
    /// which is correct for a reward that was never granted.
    /// </summary>
    internal static class QuotaRewardLedger
    {
        /// <summary>Suffix that turns a reward id into its "owed but not granted" marker.</summary>
        internal const string DeferredSuffix = ":deferred";

        /// <summary>Suffix that marks an upgrade reward paid because the ship already owned it.</summary>
        internal const string OwnedSuffix = ":owned";

        /// <summary>
        /// One-shot marker recording that this ledger has been healed of fuel rewards written
        /// as paid by the old success predicate. Every reader matches ledger tokens exactly,
        /// so an older build carrying this token simply ignores it.
        /// </summary>
        internal const string FuelHealMarker = "schema:fuel-heal.v1";

        private const string FuelKind = "fuel";
        internal const string ItemLedgerKind = "item";
        internal const string UpgradeLedgerKind = "upgrade";

        internal static string RewardId(int quota, string kind) => "q" + quota + ":" + (kind ?? string.Empty);

        // Target normalization is only for the persisted id; providers keep the original name.
        internal static string RewardId(int quota, string kind, string target)
        {
            string normalized = NormalizeTarget(target);
            return normalized.Length == 0 ? RewardId(quota, kind) : RewardId(quota, kind) + ":" + normalized;
        }

        private static string NormalizeTarget(string target) =>
            (target ?? string.Empty).Trim().ToLowerInvariant().Replace(':', '_').Replace(';', '_');

        internal static string DeferredId(string rewardId) => (rewardId ?? string.Empty) + DeferredSuffix;

        internal static bool IsPaid(ICollection<string> ledger, string rewardId) =>
            ledger != null && !string.IsNullOrEmpty(rewardId) && ledger.Contains(rewardId);

        internal static bool IsDeferred(ICollection<string> ledger, string rewardId) =>
            !IsPaid(ledger, rewardId) && ledger != null && !string.IsNullOrEmpty(rewardId) && ledger.Contains(DeferredId(rewardId));

        /// <summary>
        /// True when the reward pass recorded <paramref name="upgrade"/>'s free upgrade for
        /// <paramref name="quota"/> as paid because the ship already owned it.
        /// </summary>
        internal static bool WasOwned(ICollection<string> ledger, int quota, string upgrade) =>
            ledger != null && ledger.Contains(RewardId(quota, UpgradeLedgerKind, upgrade) + OwnedSuffix);

        /// <summary>
        /// Offers a milestone through Core while retaining the caller's persisted ledger kind.
        /// Only a delivered grant consumes the action; absent providers and full purses stay owed.
        /// </summary>
        internal static QuotaRewardOutcome ApplyBrokered(
            ICollection<string> ledger,
            int quota,
            string ledgerKind,
            string coreRewardKind,
            float amount,
            out bool wasDeferred,
            out QuotaRewardResult observed,
            out bool ledgerChanged) =>
            ApplyBrokered(ledger, quota, ledgerKind, coreRewardKind, amount, string.Empty,
                out wasDeferred, out observed, out ledgerChanged);

        /// <summary>Offers a named grant with its own paid/deferred ledger identity.</summary>
        internal static QuotaRewardOutcome ApplyBrokered(
            ICollection<string> ledger,
            int quota,
            string ledgerKind,
            string coreRewardKind,
            float amount,
            string targetId,
            out bool wasDeferred,
            out QuotaRewardResult observed,
            out bool ledgerChanged) =>
            ApplyBrokered(ledger, quota, ledgerKind, coreRewardKind, amount, targetId, false,
                out wasDeferred, out observed, out ledgerChanged);

        // ownedIsPaid: a NoHeadroom answer means the target already holds the grant (a free ship
        // upgrade the ship owns), so it is recorded as paid, with the owned marker, instead of
        // staying owed.
        private static QuotaRewardOutcome ApplyBrokered(
            ICollection<string> ledger,
            int quota,
            string ledgerKind,
            string coreRewardKind,
            float amount,
            string targetId,
            bool ownedIsPaid,
            out bool wasDeferred,
            out QuotaRewardResult observed,
            out bool ledgerChanged)
        {
            string rewardId = RewardId(quota, ledgerKind, targetId);
            wasDeferred = IsDeferred(ledger, rewardId);
            observed = QuotaRewardResult.Deferred;
            ledgerChanged = false;
            if (ledger == null || amount <= 0f)
                return QuotaRewardOutcome.NotConfigured;
            if (IsPaid(ledger, rewardId))
                return QuotaRewardOutcome.AlreadyPaid;

            // The broker answers Deferred for an absent provider; a separate availability
            // probe could drift out of step with the offer.
            observed = QuotaRewardBroker.Offer(new QuotaRewardGrant(
                coreRewardKind, rewardId, quota, amount, wasDeferred, targetId));
            bool owned = ownedIsPaid && observed == QuotaRewardResult.NoHeadroom;
            QuotaRewardOutcome outcome = RecordGrant(
                ledger, rewardId, owned || Y4NGZCore.Modules.Quota.QuotaRewardOutcome.Consumes(observed), out ledgerChanged);
            if (owned && !ledger.Contains(rewardId + OwnedSuffix))
            {
                ledger.Add(rewardId + OwnedSuffix);
                ledgerChanged = true;
            }
            return outcome;
        }

        /// <summary>
        /// Offers cached milestone grants without depending on config or engine types: each item
        /// as <c>next_landing_item</c> and each upgrade as one <c>ship_upgrade</c> level, under its
        /// own targeted ledger id. An upgrade the ship already owns (the provider answers
        /// NoHeadroom) is recorded as paid; every other undelivered grant stays owed.
        /// </summary>
        internal static void OfferMilestoneGrants(
            ICollection<string> ledger,
            int quota,
            IEnumerable<KeyValuePair<string, int>> items,
            IEnumerable<string> upgrades,
            out bool ledgerChanged)
        {
            ledgerChanged = false;
            if (ledger == null) return;
            if (items != null)
            {
                foreach (KeyValuePair<string, int> item in items)
                {
                    ApplyBrokered(ledger, quota, ItemLedgerKind, QuotaRewardKinds.NextLandingItem,
                        item.Value, item.Key, out _, out _, out bool changed);
                    ledgerChanged |= changed;
                }
            }
            if (upgrades != null)
            {
                foreach (string upgrade in upgrades)
                {
                    ApplyBrokered(ledger, quota, UpgradeLedgerKind, QuotaRewardKinds.ShipUpgrade,
                        1, upgrade, true, out _, out _, out bool changed);
                    ledgerChanged |= changed;
                }
            }
        }

        /// <summary>
        /// Applies one milestone reward exactly once. <paramref name="grant"/> must report whether
        /// it actually delivered something and is never invoked when
        /// <paramref name="providerAvailable"/> is false. Calling this repeatedly for the same
        /// reward id is idempotent, which is what makes duplicate rollover hooks harmless.
        /// </summary>
        internal static QuotaRewardOutcome Apply(
            ICollection<string> ledger,
            string rewardId,
            float amount,
            bool providerAvailable,
            Func<float, bool> grant) => Apply(ledger, rewardId, amount, providerAvailable, grant, out _);

        /// <summary>
        /// <paramref name="ledgerChanged"/> reports whether this call actually mutated the
        /// ledger, so a caller can skip persisting a pass that changed nothing. A reward that
        /// was already deferred and still cannot be granted is the steady state of the retry
        /// pass and does not count as a change.
        /// </summary>
        internal static QuotaRewardOutcome Apply(
            ICollection<string> ledger,
            string rewardId,
            float amount,
            bool providerAvailable,
            Func<float, bool> grant,
            out bool ledgerChanged)
        {
            ledgerChanged = false;
            if (ledger == null || string.IsNullOrEmpty(rewardId) || amount <= 0f)
                return QuotaRewardOutcome.NotConfigured;
            if (ledger.Contains(rewardId))
                return QuotaRewardOutcome.AlreadyPaid;

            return RecordGrant(ledger, rewardId, providerAvailable && grant != null && grant(amount), out ledgerChanged);
        }

        private static QuotaRewardOutcome RecordGrant(
            ICollection<string> ledger, string rewardId, bool granted, out bool ledgerChanged)
        {
            ledgerChanged = false;
            if (!granted)
            {
                string deferredId = DeferredId(rewardId);
                if (!ledger.Contains(deferredId))
                {
                    ledger.Add(deferredId);
                    ledgerChanged = true;
                }
                return QuotaRewardOutcome.Deferred;
            }

            if (ledger.Remove(DeferredId(rewardId))) ledgerChanged = true;
            if (!ledger.Contains(rewardId))
            {
                ledger.Add(rewardId);
                ledgerChanged = true;
            }
            return QuotaRewardOutcome.Granted;
        }

        /// <summary>
        /// One-time repair of ledgers written before the fuel success predicate was fixed. The
        /// rollover refill always ran before the milestone grant, so AddFuel returned 0 every
        /// time and every qN:fuel token in an old ledger records a payment that never happened.
        /// Each is converted back to its deferred state so the normal reward pass can pay it.
        /// Returns whether the ledger changed and therefore needs saving.
        /// </summary>
        internal static bool HealFalsePaidFuelRewards(ICollection<string> ledger)
        {
            if (ledger == null || ledger.Contains(FuelHealMarker)) return false;
            foreach (string falsePaid in ledger.Where(IsFuelRewardId).ToList())
            {
                ledger.Remove(falsePaid);
                string deferredId = DeferredId(falsePaid);
                if (!ledger.Contains(deferredId)) ledger.Add(deferredId);
            }
            ledger.Add(FuelHealMarker);
            return true;
        }

        private static bool IsFuelRewardId(string entry)
        {
            if (string.IsNullOrEmpty(entry) || entry[0] != 'q') return false;
            int separator = entry.IndexOf(':');
            if (separator < 2) return false;
            if (!string.Equals(entry.Substring(separator + 1), FuelKind, StringComparison.Ordinal)) return false;
            for (int index = 1; index < separator; index++)
                if (!char.IsDigit(entry[index])) return false;
            return true;
        }

        /// <summary>The saved ledger string as an ordinal set; empty entries are dropped.</summary>
        internal static HashSet<string> Parse(string raw) => new HashSet<string>(
            (raw ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        /// <summary>The ledger as its saved string: entries sorted ordinally, joined with ';'.</summary>
        internal static string Serialize(IEnumerable<string> ledger) =>
            string.Join(";", (ledger ?? Array.Empty<string>()).OrderBy(item => item, StringComparer.Ordinal));

        /// <summary>
        /// The ledger a new run starts from: no reward paid or owed, and the fuel heal marker, so
        /// loading it never heals anything.
        /// </summary>
        internal static HashSet<string> NewRunLedger() => new HashSet<string>(StringComparer.Ordinal) { FuelHealMarker };
    }
}
