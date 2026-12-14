using System;
using System.Collections.Generic;
using Unity.Netcode;

namespace Y4NGZCompany.Core
{
    internal static partial class QuotaProgressionRegistry
    {
        private static string _activeSaveName = string.Empty;
        private static string _cachedLedgerSave = string.Empty;
        private static HashSet<string> _cachedLedger;

        private static float _nextTokenReplayAt;
        private static int _tokenReplayAttemptsRemaining;
        private const float TokenReplayFirstDelaySeconds = 6f;
        private const float TokenReplayIntervalSeconds = 6f;
        private const int TokenReplayAttempts = 3;

        // Refilled by CurrentRewardSpecs on each call; the list, its struct specs and the comparer
        // are reused, so a refill allocates nothing.
        private static readonly List<QuotaRewardSpec> RewardSpecs = new List<QuotaRewardSpec>();
        private static readonly SpecQuotaComparer ByQuota = new SpecQuotaComparer();

        private static void ReplayLedgeredTokenGrants()
        {
            if (_enabled?.Value != true || NetworkManager.Singleton?.IsServer != true) return;
            if (!QuotaProgressionApi.IsTokenGrantCapabilityAvailable) return;

            int completedQuota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            if (completedQuota < 1) return;

            int replayed = QuotaRewardPass.ReplayPaidTokens(LoadLedger(), CurrentRewardSpecs(), completedQuota);
            if (replayed > 0)
                _log?.LogInfo($"Replayed {replayed} ledgered quota token grant(s) for connected players.");
        }

        /// <summary>
        /// The sections whose Mode grants rewards and the <c>[Quotas 10 And Later]</c> reward as one
        /// spec at <see cref="QuotaRewardPass.FirstRepeatingQuota"/>, which the pass reads as every
        /// later completed quota too; sorted by quota, from the live values.
        /// </summary>
        private static IReadOnlyList<QuotaRewardSpec> CurrentRewardSpecs()
        {
            RewardSpecs.Clear();
            foreach (QuotaMilestoneConfig milestone in Milestones.Values)
            {
                if (milestone != null && milestone.Mode.Value.GrantsRewards())
                    RewardSpecs.Add(milestone.Rewards.Spec(milestone.Quota));
            }
            if (_repeatingReward != null)
                RewardSpecs.Add(_repeatingReward.Spec(QuotaRewardPass.FirstRepeatingQuota));
            RewardSpecs.Sort(ByQuota);
            return RewardSpecs;
        }

        private sealed class SpecQuotaComparer : IComparer<QuotaRewardSpec>
        {
            public int Compare(QuotaRewardSpec a, QuotaRewardSpec b) => a.Quota.CompareTo(b.Quota);
        }

        private static HashSet<string> LoadLedger()
        {
            string saveName = CurrentSaveName();
            if (_cachedLedger != null && string.Equals(_cachedLedgerSave, saveName, StringComparison.Ordinal))
                return _cachedLedger;
            bool loadFailed = false;
            try
            {
                _cachedLedger = QuotaRewardLedger.Parse(ES3.Load<string>(LedgerSaveKey, saveName, string.Empty));
            }
            catch (Exception ex)
            {
                loadFailed = true;
                _cachedLedger = new HashSet<string>(StringComparer.Ordinal);
                _log?.LogWarning($"Quota progression ledger load failed: {ex.Message}");
            }
            _cachedLedgerSave = saveName;
            // Never heal a ledger that failed to load: the empty set is a read failure, not a
            // history, and writing the heal marker over it would destroy the real one.
            if (!loadFailed && QuotaRewardLedger.HealFalsePaidFuelRewards(_cachedLedger))
            {
                _log?.LogInfo("Quota progression ledger healed: fuel milestones recorded as paid before the grant predicate was fixed are owed again.");
                SaveLedger(_cachedLedger);
            }
            return _cachedLedger;
        }

        // failureEffect, when given, ends the Warning with what the failed write leaves behind.
        private static void SaveLedger(HashSet<string> ledger, string failureEffect = null)
        {
            _cachedLedger = ledger;
            _cachedLedgerSave = CurrentSaveName();
            try { ES3.Save(LedgerSaveKey, QuotaRewardLedger.Serialize(ledger), _cachedLedgerSave); }
            catch (Exception ex)
            {
                _log?.LogWarning($"Quota progression ledger save failed: {ex.Message}"
                    + (string.IsNullOrEmpty(failureEffect) ? string.Empty : "; " + failureEffect));
            }
        }

        private static string CurrentSaveName() => GameNetworkManager.Instance?.currentSaveFileName ?? "unsaved";
        private static int StableHash(string value)
        {
            unchecked
            {
                int hash = 17;
                foreach (char c in value ?? string.Empty) hash = hash * 31 + c;
                return hash == int.MinValue ? 0 : hash;
            }
        }
    }
}
