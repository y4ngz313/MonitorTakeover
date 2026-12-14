using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZCompany.Core
{
    /// <summary>One parsed GrantItems entry (#1741).</summary>
    internal readonly struct QuotaItemGrant
    {
        public readonly string Name;
        public readonly int Count;

        public QuotaItemGrant(string name, int count)
        {
            Name = name;
            Count = count;
        }
    }

    /// <summary>
    /// #1741: pure parsing of the per-quota GrantItems / GrantShipUpgrade / ForceRoute /
    /// DeadlineDays values. Unity-free so the off-engine harnesses can link it. Every rejected
    /// entry calls <c>warn</c> once with section-free text; the caller prefixes the section.
    /// </summary>
    internal static class QuotaMilestoneGrantParser
    {
        internal const int MaxDeadlineDays = 14;
        internal const int MaxItemCount = 20;

        internal static int ClampDeadlineDays(int days) =>
            days < 0 ? 0 : days > MaxDeadlineDays ? MaxDeadlineDays : days;

        internal static IReadOnlyList<QuotaItemGrant> ParseItems(string raw, Action<string> warn)
        {
            var result = new List<QuotaItemGrant>();
            if (string.IsNullOrWhiteSpace(raw)) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string piece in raw.Split(';'))
            {
                string entry = piece.Trim();
                if (entry.Length == 0) continue;

                string name = entry;
                int count = 1;
                int bar = entry.IndexOf('|');
                if (bar >= 0)
                {
                    name = entry.Substring(0, bar).Trim();
                    string countText = entry.Substring(bar + 1).Trim();
                    if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out count))
                    {
                        Warn(warn, "GrantItems", entry, "count '" + countText + "' is not a whole number");
                        continue;
                    }
                    if (count < 1 || count > MaxItemCount)
                    {
                        Warn(warn, "GrantItems", entry, "count must be 1-" + MaxItemCount.ToString(CultureInfo.InvariantCulture));
                        continue;
                    }
                }

                if (name.Length == 0)
                {
                    Warn(warn, "GrantItems", entry, "item name is blank");
                    continue;
                }
                if (name.IndexOf(':') >= 0)
                {
                    Warn(warn, "GrantItems", entry, "item name must not contain ':'");
                    continue;
                }
                if (!seen.Add(name))
                {
                    Warn(warn, "GrantItems", entry, "duplicate item name (first entry wins)");
                    continue;
                }
                result.Add(new QuotaItemGrant(name, count));
            }
            return result;
        }

        internal static IReadOnlyList<string> ParseUpgrades(string raw, Action<string> warn)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string piece in raw.Split(';'))
            {
                string entry = piece.Trim();
                if (entry.Length == 0) continue;
                if (entry.IndexOf(':') >= 0)
                {
                    Warn(warn, "GrantShipUpgrade", entry, "upgrade name must not contain ':'");
                    continue;
                }
                if (!seen.Add(entry))
                {
                    Warn(warn, "GrantShipUpgrade", entry, "duplicate upgrade name");
                    continue;
                }
                result.Add(entry);
            }
            return result;
        }

        internal static string NormalizeRouteName(string raw) => raw == null ? string.Empty : raw.Trim();

        private static void Warn(Action<string> warn, string key, string entry, string reason) =>
            warn?.Invoke(key + " entry '" + entry + "' skipped: " + reason);
    }
}
