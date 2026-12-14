using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Y4NGZCore.Modules.Routes;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// #1741: the forced route a <c>[Quota N] ForceRoute</c> sets after quota N's ceremony. While
    /// active, the only route the crew may take is the locked moon, until the ship lands there
    /// once.
    ///
    /// <para>Unity-free so the off-engine harnesses can execute it. The host owns the state
    /// (<c>TakeoverRoutePolicy</c> activates, clears, persists and replicates it); a client
    /// only mirrors what the host sent through <see cref="Apply"/>. Route index and level id are
    /// the same number here, as they are for vanilla's <c>ChangeLevelServerRpc</c> and for Ship
    /// Systems' catalogue.</para>
    ///
    /// <para>Published as Core's <see cref="IFinaleRoutePolicy"/>, so Ship Systems' terminal
    /// collapses its catalogue to the locked moon and refuses every other route with
    /// <see cref="GetRouteDenialText"/>. It hides nothing by name.</para>
    /// </summary>
    internal sealed class TakeoverRouteLock : IFinaleRoutePolicy
    {
        /// <summary>The synthetic constellation Ship Systems lists the locked moon under.</summary>
        internal const string AssignedRouteConstellationName = "ASSIGNED ROUTE";

        internal bool IsActive { get; private set; }
        internal int LevelId { get; private set; } = -1;
        internal string PlanetName { get; private set; } = string.Empty;

        /// <summary>Locks routing to <paramref name="levelId"/>. True when the state changed.</summary>
        internal bool Activate(int levelId, string planetName) => Apply(true, levelId, planetName);

        /// <summary>Releases the lock. True when it was active.</summary>
        internal bool Clear() => Apply(false, -1, string.Empty);

        /// <summary>
        /// The ship landed on <paramref name="levelId"/>. Clears the lock when that is the locked
        /// moon; true when it did.
        /// </summary>
        internal bool OnLanded(int levelId) => IsActive && levelId == LevelId && Clear();

        /// <summary>
        /// Sets the whole state at once — the host's own writes and a client applying the host's
        /// snapshot. An active lock needs a non-negative level id; anything else clears. True when
        /// the state changed.
        /// </summary>
        internal bool Apply(bool active, int levelId, string planetName)
        {
            if (!active || levelId < 0)
            {
                active = false;
                levelId = -1;
                planetName = string.Empty;
            }

            planetName = planetName ?? string.Empty;
            if (IsActive == active && LevelId == levelId && string.Equals(PlanetName, planetName, StringComparison.Ordinal))
                return false;

            IsActive = active;
            LevelId = levelId;
            PlanetName = planetName;
            return true;
        }

        /// <summary>
        /// Resolves a configured moon name against the installed levels. Case-insensitive, and
        /// vanilla's number prefix is optional on either side: <c>8 Titan</c>, <c>8-Titan</c> and
        /// <c>Titan</c> all match the level named <c>8 Titan</c>. Same rules as the UnlockMoons
        /// keys (<c>QuotaProgressionRegistry.MoonKey</c> plus its letters-and-digits compare). A
        /// full-name match wins over a prefix-stripped one, so a configured <c>8 Titan</c> picks
        /// that level even when another moon is also called Titan.
        /// </summary>
        internal static bool TryResolve(
            string configuredName,
            IEnumerable<(int levelId, string planetName)> levels,
            out int levelId,
            out string planetName)
        {
            levelId = -1;
            planetName = string.Empty;
            if (string.IsNullOrWhiteSpace(configuredName) || levels == null)
                return false;

            string full = Normalize(configuredName);
            string key = Normalize(MoonKey(configuredName));
            if (key.Length == 0)
                return false;

            int keyMatchId = -1;
            string keyMatchName = null;
            foreach ((int id, string name) in levels)
            {
                if (id < 0 || string.IsNullOrWhiteSpace(name))
                    continue;

                if (Normalize(name) == full)
                {
                    levelId = id;
                    planetName = name;
                    return true;
                }

                if (keyMatchName == null && Normalize(MoonKey(name)) == key)
                {
                    keyMatchId = id;
                    keyMatchName = name;
                }
            }

            if (keyMatchName == null)
                return false;

            levelId = keyMatchId;
            planetName = keyMatchName;
            return true;
        }

        /// <summary>
        /// A moon name without vanilla's <c>41-</c> / <c>8 </c> numeric prefix, as the terminal
        /// shows it. Mirrors <c>QuotaProgressionRegistry.MoonKey</c>: only digits followed by a
        /// separator are stripped, so a moon literally named <c>5</c> survives.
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

        private static string Normalize(string value)
        {
            var builder = new StringBuilder((value ?? string.Empty).Length);
            foreach (char c in value ?? string.Empty)
            {
                if (char.IsLetterOrDigit(c))
                    builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }

        // -- IFinaleRoutePolicy ---------------------------------------------------------------

        public bool IsFinaleActive => IsActive;

        public void EnsureCatalogueFilterInstalled()
        {
        }

        public bool TryGetForcedRoute(out int routeIndex, out string constellationName)
        {
            routeIndex = IsActive ? LevelId : -1;
            constellationName = IsActive ? AssignedRouteConstellationName : string.Empty;
            return IsActive;
        }

        public bool IsRouteVisibleInCatalogue(int routeIndex, object level) => !IsActive || routeIndex == LevelId;

        public bool IsHiddenConstellationName(string displayName) => false;

        public bool IsHiddenMoonName(string moonName) => false;

        public bool ShouldBlockRouteAttempt(int requestedLevelIndex) => IsActive && requestedLevelIndex != LevelId;

        public string GetRouteDenialText(int requestedLevelIndex)
        {
            if (!ShouldBlockRouteAttempt(requestedLevelIndex))
                return string.Empty;

            string moon = MoonKey(PlanetName);
            moon = moon.Length > 0 ? moon.ToUpperInvariant() : "THE ASSIGNED MOON";
            return $"COMPANY ORDERS: ROUTE LOCKED TO {moon}. LAND THERE ONCE TO UNLOCK OTHER ROUTES.";
        }
    }

    /// <summary>
    /// #1741: one host snapshot of the active quota period: its pricing window and the forced
    /// route. Clients apply it into <see cref="QuotaPeriodState"/> and the route lock.
    /// </summary>
    internal readonly struct QuotaPeriodStateSnapshot
    {
        /// <summary>
        /// Pricing window of the active period: the days its buying rate ramps over
        /// (<see cref="QuotaPeriodState.PricingWindowDays"/>; 0 = vanilla's rate). Never a deadline.
        /// </summary>
        public readonly int DeadlineDays;
        public readonly bool RouteActive;
        public readonly int RouteLevelId;
        public readonly string RoutePlanetName;

        public QuotaPeriodStateSnapshot(int deadlineDays, bool routeActive, int routeLevelId, string routePlanetName)
        {
            DeadlineDays = deadlineDays;
            RouteActive = routeActive && routeLevelId >= 0;
            RouteLevelId = RouteActive ? routeLevelId : -1;
            RoutePlanetName = RouteActive ? routePlanetName ?? string.Empty : string.Empty;
        }

        internal bool SameAs(in QuotaPeriodStateSnapshot other) =>
            DeadlineDays == other.DeadlineDays
            && RouteActive == other.RouteActive
            && RouteLevelId == other.RouteLevelId
            && string.Equals(RoutePlanetName, other.RoutePlanetName, StringComparison.Ordinal);
    }

    /// <summary>
    /// #1741: wire codec of <see cref="MessageName"/>. Layout (little-endian, BinaryWriter):
    /// format byte, int32 pricing window days, bool route active, int32 level id, uint16 planet-name
    /// byte count, UTF-8 planet name. A shape change gets a new format byte and a new message
    /// name.
    /// </summary>
    internal static class QuotaPeriodStateWire
    {
        internal const string MessageName = "Y4NGZCompany.QuotaPeriodState.v1";
        internal const byte Format = 1;
        internal const int MaxPlanetNameBytes = 256;

        /// <summary>Upper bound of an encoded snapshot, for sizing the transport buffer.</summary>
        internal const int MaxEncodedBytes = 1 + sizeof(int) + 1 + sizeof(int) + sizeof(ushort) + MaxPlanetNameBytes;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static byte[] Encode(in QuotaPeriodStateSnapshot state)
        {
            byte[] name = EncodeName(state.RouteActive ? state.RoutePlanetName : string.Empty);
            using (var stream = new MemoryStream(1 + sizeof(int) + 1 + sizeof(int) + sizeof(ushort) + name.Length))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Format);
                writer.Write(state.DeadlineDays);
                writer.Write(state.RouteActive);
                writer.Write(state.RouteActive ? state.RouteLevelId : -1);
                writer.Write((ushort)name.Length);
                writer.Write(name);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>False for a null, truncated or malformed blob, or an unknown format.</summary>
        internal static bool TryDecode(byte[] data, out QuotaPeriodStateSnapshot state)
        {
            state = default;
            if (data == null || data.Length == 0)
                return false;

            try
            {
                using (var stream = new MemoryStream(data, false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadByte() != Format)
                        return false;

                    int days = reader.ReadInt32();
                    byte activeByte = reader.ReadByte();
                    int levelId = reader.ReadInt32();
                    int nameLength = reader.ReadUInt16();
                    if (days < 0 || days > QuotaMilestoneGrantParser.MaxDeadlineDays)
                        return false;
                    if (activeByte > 1 || nameLength > MaxPlanetNameBytes)
                        return false;

                    bool active = activeByte == 1;
                    if (active && levelId < 0)
                        return false;

                    byte[] name = reader.ReadBytes(nameLength);
                    if (name.Length != nameLength)
                        return false;

                    state = new QuotaPeriodStateSnapshot(days, active, levelId, StrictUtf8.GetString(name));
                    return true;
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        // Trims by whole characters, never mid-sequence, so the cap cannot produce invalid UTF-8.
        // Encoding.UTF8 replaces a lone surrogate rather than throwing; only decode is strict.
        private static byte[] EncodeName(string name)
        {
            string value = name ?? string.Empty;
            while (value.Length > 0 && Encoding.UTF8.GetByteCount(value) > MaxPlanetNameBytes)
                value = value.Substring(0, char.IsLowSurrogate(value[value.Length - 1]) && value.Length > 1 ? value.Length - 2 : value.Length - 1);

            return Encoding.UTF8.GetBytes(value);
        }
    }
}
