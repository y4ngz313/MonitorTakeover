using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Netcode;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.Core
{
    internal static partial class QuotaProgressionRegistry
    {
        private static bool _hasAuthoritativeUpgradeSnapshot;
        private static readonly HashSet<string> AuthoritativeUnlockedUpgrades = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> AuthoritativeConstellationUnlockQuotas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> AuthoritativeSuitUnlockQuotas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> AuthoritativeStoreItemUnlockQuotas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> AuthoritativeMoonUnlockQuotas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static int _authoritativeQuota;
        private static float _nextSnapshotAt;

        // -- Neutral unlock gates ----------------------------------------------
        // Keyed on (category, stable string), so the quota milestone owner -- this file -- has
        // no compile-time dependency on the Contracted or Ship Systems feature assemblies. The
        // strings are the enum member names the milestone config file contains.

        internal static bool IsContractUnlocked(string contractId, int completedQuotas)
        {
            return IsNamedUnlockSatisfied(contractId, completedQuotas, milestone => milestone.Contracts);
        }

        internal static bool IsShipUpgradePurchaseUnlocked(string upgradeId, int completedQuotas)
        {
            if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer && _hasAuthoritativeUpgradeSnapshot)
                return AuthoritativeUnlockedUpgrades.Contains(Normalize(upgradeId));
            return IsNamedUnlockSatisfied(upgradeId, completedQuotas, milestone => milestone.Upgrades);
        }

        internal static bool IsConstellationUnlocked(string name, int completedQuotas)
        {
            return IsNamedUnlockSatisfied(name, completedQuotas, milestone => milestone.Constellations);
        }

        internal static bool TryGetConstellationUnlockQuota(string name, out int quota)
        {
            quota = 0;
            if (_enabled?.Value != true || string.IsNullOrWhiteSpace(name)) return false;
            if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer && _hasAuthoritativeUpgradeSnapshot)
                return AuthoritativeConstellationUnlockQuotas.TryGetValue(Normalize(name), out quota);
            foreach (QuotaMilestoneConfig milestone in Milestones.Values.Where(m => m.Mode.Value.GrantsRewards()).OrderBy(m => m.Quota))
            {
                if (!milestone.Constellations.Any(item => Normalize(item) == Normalize(name))) continue;
                quota = milestone.Quota;
                return true;
            }
            return false;
        }

        internal static bool IsSuitUnlocked(string name)
        {
            return IsRuleUnlocked(name, AuthoritativeSuitUnlockQuotas, milestone => milestone.Suits);
        }

        internal static bool IsStoreItemUnlocked(string name)
        {
            return IsRuleUnlocked(name, AuthoritativeStoreItemUnlockQuotas, milestone => milestone.StoreItems);
        }

        // -- Moon unlocks -------------------------------------------------------
        // Keyed like suits and store items: a rule string of name=quota pairs the host
        // publishes, a client-side authoritative copy, and the local milestone config on the
        // host. The name is the moon as the terminal shows it; MoonKey strips vanilla's
        // numeric prefix so "8-Titan", "8 Titan" and "Titan" are one moon.

        internal static bool IsMoonUnlocked(string planetName)
        {
            return IsRuleUnlocked(MoonKey(planetName), AuthoritativeMoonUnlockQuotas, milestone => milestone.Moons.Select(MoonKey));
        }

        internal static bool TryGetMoonUnlockQuota(string planetName, out int quota)
        {
            quota = 0;
            string key = MoonKey(planetName);
            if (_enabled?.Value != true || string.IsNullOrWhiteSpace(key)) return false;
            if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer && _hasAuthoritativeUpgradeSnapshot)
                return AuthoritativeMoonUnlockQuotas.TryGetValue(Normalize(key), out quota);
            foreach (QuotaMilestoneConfig milestone in Milestones.Values.Where(m => m.Mode.Value.GrantsRewards()).OrderBy(m => m.Quota))
            {
                if (!milestone.Moons.Any(item => Normalize(MoonKey(item)) == Normalize(key))) continue;
                quota = milestone.Quota;
                return true;
            }
            return false;
        }

        /// <summary>
        /// A moon name without vanilla's "41-" / "8 " numeric prefix. Only a prefix of digits
        /// followed by a separator is stripped, so a moon that is literally named "5" survives.
        /// </summary>
        internal static string MoonKey(string planetName)
        {
            string value = (planetName ?? string.Empty).Trim();
            int digits = 0;
            while (digits < value.Length && char.IsDigit(value[digits])) digits++;
            if (digits > 0 && digits < value.Length && (value[digits] == '-' || value[digits] == ' ' || value[digits] == '_'))
                value = value.Substring(digits + 1);
            return value.Trim();
        }

        private static bool IsRuleUnlocked(string name, Dictionary<string, int> authoritative, Func<QuotaMilestoneConfig, IEnumerable<string>> selector)
        {
            if (_enabled?.Value != true || string.IsNullOrWhiteSpace(name)) return true;
            if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer && _hasAuthoritativeUpgradeSnapshot)
                return !authoritative.TryGetValue(Normalize(name), out int required) || _authoritativeQuota >= required;
            int completedQuotas = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            return IsNamedUnlockSatisfied(name, completedQuotas, selector);
        }

        /// <summary>
        /// Quota <paramref name="quota"/> as the reward screen reads it: its <c>[Quota N]</c>
        /// section, or past them <see cref="RepeatingSummary"/>.
        /// </summary>
        internal static QuotaMilestoneSummary GetMilestoneSummary(int quota)
        {
            if (!Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone) || milestone == null) return RepeatingSummary(quota);
            return new QuotaMilestoneSummary
            {
                Quota = milestone.Quota,
                Mode = milestone.Mode.Value,
                Contracts = milestone.Contracts.ToArray(),
                ShipUpgrades = milestone.Upgrades.ToArray(),
                Constellations = milestone.Constellations.ToArray(),
                Moons = milestone.Moons.ToArray(),
                Suits = milestone.Suits.ToArray(),
                StoreItems = milestone.StoreItems.ToArray(),
                ForcedRouteName = milestone.Options?.ForcedRouteName ?? string.Empty,
                Rewards = milestone.Rewards.Spec(milestone.Quota)
            };
        }

        /// <summary>
        /// For a quota from <see cref="QuotaRewardPass.FirstRepeatingQuota"/> to
        /// <see cref="QuotaRewardPass.MaxRepeatingQuota"/>, the <c>[Quotas 10 And Later]</c> reward
        /// for that one quota, with no unlock or forced route and the Mode of a quota without a
        /// section. Null for any other quota and when the repeating reward pays nothing.
        /// </summary>
        private static QuotaMilestoneSummary RepeatingSummary(int quota)
        {
            if (_repeatingReward == null || quota < QuotaRewardPass.FirstRepeatingQuota || quota > QuotaRewardPass.MaxRepeatingQuota)
                return null;
            QuotaRewardSpec rewards = _repeatingReward.Spec(quota);
            if (rewards.PaysNothing) return null;
            return new QuotaMilestoneSummary
            {
                Quota = quota,
                Mode = NoSectionMode,
                Contracts = Array.Empty<string>(),
                ShipUpgrades = Array.Empty<string>(),
                Constellations = Array.Empty<string>(),
                Moons = Array.Empty<string>(),
                Suits = Array.Empty<string>(),
                StoreItems = Array.Empty<string>(),
                ForcedRouteName = string.Empty,
                Rewards = rewards
            };
        }

        private static bool IsNamedUnlockSatisfied(string name, int completedQuotas, Func<QuotaMilestoneConfig, IEnumerable<string>> selector)
        {
            if (_enabled?.Value != true || string.IsNullOrWhiteSpace(name)) return true;
            int? required = null;
            foreach (QuotaMilestoneConfig milestone in Milestones.Values.Where(m => m.Mode.Value.GrantsRewards()).OrderBy(m => m.Quota))
            {
                if (selector(milestone).Any(item => Normalize(item) == Normalize(name)))
                {
                    required = milestone.Quota;
                    break;
                }
            }
            return !required.HasValue || completedQuotas >= required.Value;
        }

        private static void SendGateSnapshot()
        {
            CustomMessagingManager manager = NetworkManager.Singleton?.CustomMessagingManager;
            if (manager == null || NetworkManager.Singleton?.IsServer != true) return;
            int quota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            // The ship-upgrade ID list belongs to the owning module and arrives as a
            // Y4NGZCore catalogue. With Ship Systems absent the catalogue is empty and the
            // snapshot gates no upgrades, which is the right answer for a profile with none.
            string unlocked = string.Join(",", QuotaUnlockCatalogs
                .GetStableIds(QuotaUnlockCategories.ShipUpgrade)
                .Where(id => IsNamedUnlockSatisfied(id, quota, milestone => milestone.Upgrades))
                .Select(Normalize));
            string constellationRules = BuildRuleString(milestone => milestone.Constellations);
            string suitRules = BuildRuleString(milestone => milestone.Suits);
            string storeItemRules = BuildRuleString(milestone => milestone.StoreItems);
            using (var writer = new FastBufferWriter(17408, Allocator.Temp))
            {
                writer.WriteValueSafe(quota);
                FixedString4096Bytes values = TruncateFixed(unlocked, 1000, quota, "UnlockShipUpgradePurchases rules");
                FixedString4096Bytes constellationValues = TruncateFixed(constellationRules, 1000, quota, "UnlockConstellations rules");
                FixedString4096Bytes suitValues = TruncateFixed(suitRules, 1000, quota, "UnlockSuits rules");
                FixedString4096Bytes storeItemValues = TruncateFixed(storeItemRules, 1000, quota, "UnlockStoreItems rules");
                writer.WriteValueSafe(values);
                writer.WriteValueSafe(constellationValues);
                writer.WriteValueSafe(suitValues);
                writer.WriteValueSafe(storeItemValues);
                manager.SendNamedMessageToAll(GateSnapshotMessage, writer);
            }
            SendMoonRules(manager, quota);
            QuotaProgressionSuitGate.OnUnlockStateMaybeChanged(quota);
            SendQuotaStatus(manager);
        }

        /// <summary>
        /// #862. Sent beside every gate snapshot, in its own message, so the snapshot's frozen
        /// four-field layout stays readable by every 1.x peer. Same rule-string shape as the
        /// suit and store-item rules; a client that never registered the handler keeps an empty
        /// authoritative map and gates nothing locally, which is exactly the pre-#862 client.
        /// </summary>
        private static void SendMoonRules(CustomMessagingManager manager, int quota)
        {
            if (manager == null) return;
            string moonRules = BuildRuleString(milestone => milestone.Moons.Select(MoonKey));
            using (var writer = new FastBufferWriter(4608, Allocator.Temp))
            {
                writer.WriteValueSafe(quota);
                FixedString4096Bytes moonValues = TruncateFixed(moonRules, 1000, quota, "UnlockMoons rules");
                writer.WriteValueSafe(moonValues);
                manager.SendNamedMessageToAll(MoonRulesMessage, writer);
            }
        }

        private static void OnMoonRulesMessage(ulong sender, FastBufferReader reader)
        {
            if (sender != NetworkManager.ServerClientId) return;
            reader.ReadValueSafe(out int quota);
            reader.ReadValueSafe(out FixedString4096Bytes moonValues);
            ParseRuleString(moonValues.ToString(), AuthoritativeMoonUnlockQuotas);
            // The snapshot that travelled just before this already set the authoritative quota;
            // taking the max keeps a reordered pair from moving it backwards.
            _authoritativeQuota = Math.Max(_authoritativeQuota, Math.Max(0, quota));
        }

        private static string BuildRuleString(Func<QuotaMilestoneConfig, IEnumerable<string>> selector)
        {
            return string.Join(";", Milestones.Values
                .Where(m => m.Mode.Value.GrantsRewards())
                .OrderBy(m => m.Quota)
                .SelectMany(m => selector(m).Select(name => Normalize(name) + "=" + m.Quota))
                .GroupBy(entry => entry.Substring(0, entry.IndexOf('=')), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()));
        }

        private static void ParseRuleString(string rules, Dictionary<string, int> target)
        {
            target.Clear();
            foreach (string entry in (rules ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = entry.IndexOf('=');
                if (separator <= 0 || !int.TryParse(entry.Substring(separator + 1), out int requiredQuota)) continue;
                target[Normalize(entry.Substring(0, separator))] = requiredQuota;
            }
        }

        private static void OnGateSnapshotMessage(ulong sender, FastBufferReader reader)
        {
            if (sender != NetworkManager.ServerClientId) return;
            reader.ReadValueSafe(out int quota);
            reader.ReadValueSafe(out FixedString4096Bytes values);
            reader.ReadValueSafe(out FixedString4096Bytes constellationValues);
            reader.ReadValueSafe(out FixedString4096Bytes suitValues);
            reader.ReadValueSafe(out FixedString4096Bytes storeItemValues);
            AuthoritativeUnlockedUpgrades.Clear();
            foreach (string value in values.ToString().Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                AuthoritativeUnlockedUpgrades.Add(Normalize(value));
            ParseRuleString(constellationValues.ToString(), AuthoritativeConstellationUnlockQuotas);
            ParseRuleString(suitValues.ToString(), AuthoritativeSuitUnlockQuotas);
            ParseRuleString(storeItemValues.ToString(), AuthoritativeStoreItemUnlockQuotas);
            _authoritativeQuota = Math.Max(0, quota);
            _hasAuthoritativeUpgradeSnapshot = true;
            QuotaProgressionSuitGate.OnUnlockStateMaybeChanged(_authoritativeQuota);
        }

        private static string Normalize(string value) => new string((value ?? string.Empty).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }
}
