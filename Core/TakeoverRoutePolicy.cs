using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// #1741: the host side of the forced route and the replication of the active quota period
    /// (<see cref="QuotaPeriodStateWire"/>). Thin Unity/NGO glue over the pure
    /// <see cref="TakeoverRouteLock"/>.
    ///
    /// <para><b>Authority.</b> Only the host activates, clears and persists the lock: at quota N's
    /// ceremony point when <c>[Quota N] ForceRoute</c> resolves, when the ship lands on the locked
    /// moon, and when the crew is fired. Clients never read their own config for it; they apply
    /// the host's snapshot, which goes to everyone on change and every
    /// <see cref="BroadcastIntervalSeconds"/>, and to a joining client on connect.</para>
    ///
    /// <para><b>Persistence.</b> The locked moon's planet name is saved under
    /// <see cref="SaveKey"/> in the host's current save file and re-resolved by name on load, so a
    /// moon mod that shifts level ids between sessions cannot move the lock. A missing key is no
    /// lock. The same load restores the running period's deadline window
    /// (<see cref="DeadlineWindowSaveKey"/>), which QuotaDeadlinePatch saves whenever vanilla
    /// saves its own deadline.</para>
    /// </summary>
    internal static class TakeoverRoutePolicy
    {
        internal const string SaveKey = "Y4NGZCompany.QuotaForcedRoute.v1";

        /// <summary>
        /// The window the running quota period was started with, as
        /// <see cref="QuotaDeadlineWindowRecord.Encode"/> writes it (<c>"period:days"</c>). Absent
        /// when the period has none, so a profile that never sets a window leaves no trace.
        /// </summary>
        internal const string DeadlineWindowSaveKey = "Y4NGZCompany.QuotaDeadlineWindow.v1";

        private const float BroadcastIntervalSeconds = 5f;

        /// <summary>The lock every reader shares: Core's finale route policy and the vanilla terminal gate.</summary>
        internal static readonly TakeoverRouteLock Lock = new TakeoverRouteLock();

        private static readonly HashSet<string> WarnedUnresolvedRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static ManualLogSource _log;
        private static NamedMessageRegistration _registration;
        private static QuotaPeriodStateSnapshot _lastSent;
        private static bool _hasLastSent;
        private static float _nextBroadcastAt;
        private static string _loadedSaveName;
        private static bool _rerouteOwed;
        private static int _lockQuota;
        private static bool _warnedMalformed;

        internal static void Initialize(ManualLogSource log)
        {
            _log = log;
            if (_registration != null)
                return;

            // Published unconditionally: inactive, the policy hides and blocks nothing, which is
            // the same answer Ship Systems gets when no policy is registered at all.
            ModuleCapabilityRegistry.Register(ModuleCapabilities.FinaleRoutePolicy, Lock);
            QuotaProgressionRegistry.HostCeremonyPoint += OnHostCeremonyPoint;

            _registration = new NamedMessageRegistration(
                "Monitor Takeover quota period state",
                new NamedMessageHandler(QuotaPeriodStateWire.MessageName, OnPeriodStateMessage));
            _registration.Registered += OnRegistered;
            _registration.Unregistering += OnUnregistering;
        }

        /// <summary>
        /// Resolves a configured moon name against the installed levels (route index = level
        /// index). False when no level matches or the levels are not loaded yet.
        /// </summary>
        internal static bool TryResolveRouteName(string configuredName, out int levelId, out string planetName)
        {
            levelId = -1;
            planetName = string.Empty;
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.levels == null)
                return false;

            return TakeoverRouteLock.TryResolve(configuredName, EnumerateLevels(round.levels), out levelId, out planetName);
        }

        internal static void Tick()
        {
            NamedMessageRegistration registration = _registration;
            if (registration == null)
                return;

            registration.EnsureRegistered();

            // Reading the latch is what releases it, and raises Unregistering, once the session
            // that owned it has ended.
            NetworkManager network = registration.RegisteredNetworkManager;
            if (network == null || !network.IsServer)
                return;

            StartOfRound round = StartOfRound.Instance;
            if (round == null)
                return;

            if (_loadedSaveName != null && !string.Equals(_loadedSaveName, CurrentSaveName(), StringComparison.Ordinal))
                LoadForCurrentSave();

            if (round.shipHasLanded && Lock.OnLanded(round.currentLevelID))
            {
                _rerouteOwed = false;
                Persist();
                _log?.LogInfo($"[QuotaProgression] Forced route released: the ship landed on level {round.currentLevelID}.");
            }

            TryReroute(round);
            BroadcastIfDue(network, force: false);
        }

        /// <summary>
        /// Host only: the host just applied its save (<c>StartOfRound.SetTimeAndPlanetToSavedSettings</c>),
        /// so the levels are installed and the save identity is final for this session.
        /// </summary>
        internal static void OnHostSaveLoaded()
        {
            LoadForCurrentSave();
        }

        /// <summary>Host only: the crew was fired; the forced route goes with the run.</summary>
        internal static void ClearForcedRoute(string reason)
        {
            _rerouteOwed = false;
            bool changed = Lock.Clear();
            Persist();
            if (!changed)
                return;

            _log?.LogInfo($"[QuotaProgression] Forced route cleared: {reason}.");
            NetworkManager network = NetworkManager.Singleton;
            if (network != null && network.IsServer)
                BroadcastIfDue(network, force: true);
        }

        private static void OnHostCeremonyPoint(int completedQuota)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            if (!QuotaProgressionRegistry.TryGetMilestoneOptions(completedQuota, out QuotaMilestoneOptions options))
                return;

            string configured = options.ForcedRouteName;
            if (string.IsNullOrEmpty(configured))
                return;

            if (!TryResolveRouteName(configured, out int levelId, out string planetName))
            {
                if (WarnedUnresolvedRoutes.Add(configured))
                    _log?.LogWarning($"[Quota {completedQuota}] ForceRoute '{configured}' matches no installed moon; no route is forced.");
                return;
            }

            Lock.Activate(levelId, planetName);
            _lockQuota = completedQuota;
            _rerouteOwed = true;
            Persist();
            _log?.LogInfo($"[QuotaProgression] Quota {completedQuota} forced the route to '{planetName}' (level {levelId}) until the crew lands there.");
            BroadcastIfDue(network, force: true);
            TryReroute(StartOfRound.Instance);
        }

        /// <summary>
        /// The free reroute a fresh lock owes. Attempted once, the first tick the ship is idle in
        /// orbit: through vanilla's own <c>ChangeLevelServerRpc</c> with the current credit total,
        /// so nothing is charged and every route gate (ours, Ship Systems' fuel) still applies. A
        /// refusal is not retried; the crew can still route there from the terminal.
        /// </summary>
        private static void TryReroute(StartOfRound round)
        {
            if (!_rerouteOwed || round == null)
                return;

            if (!Lock.IsActive || round.currentLevelID == Lock.LevelId)
            {
                _rerouteOwed = false;
                return;
            }

            if (!round.inShipPhase || round.travellingToNewLevel || round.shipHasLanded || round.shipIsLeaving
                || round.beganLoadingNewLevel || round.isChallengeFile || round.firingPlayersCutsceneRunning
                || (RoundManager.Instance != null && RoundManager.Instance.dungeonIsGenerating))
                return;

            _rerouteOwed = false;
            Terminal terminal = UnityEngine.Object.FindObjectOfType<Terminal>();
            if (terminal == null)
            {
                _log?.LogWarning($"[QuotaProgression] Could not reroute to '{Lock.PlanetName}': no terminal in the scene.");
                return;
            }

            round.ChangeLevelServerRpc(Lock.LevelId, terminal.groupCredits);
            if (round.travellingToNewLevel)
                _log?.LogInfo($"[QuotaProgression] Rerouted the ship to '{Lock.PlanetName}' free of charge (quota {_lockQuota} forced route).");
            else
                _log?.LogWarning($"[QuotaProgression] The free reroute to '{Lock.PlanetName}' was refused; the crew can still route there from the terminal.");
        }

        private static void BroadcastIfDue(NetworkManager network, bool force)
        {
            if (!TryBuildHostSnapshot(out QuotaPeriodStateSnapshot snapshot))
                return;

            float now = Time.realtimeSinceStartup;
            if (!force && _hasLastSent && snapshot.SameAs(_lastSent) && now < _nextBroadcastAt)
                return;

            bool daysChanged = !_hasLastSent || snapshot.DeadlineDays != _lastSent.DeadlineDays;
            _lastSent = snapshot;
            _hasLastSent = true;
            _nextBroadcastAt = now + BroadcastIntervalSeconds;
            Send(network, snapshot, null);

            // The host's half of the clients' re-price on receipt, so every peer prices the new
            // window (orbit only; see QuotaDeadlinePatch).
            if (daysChanged)
                QuotaDeadlinePatch.RepriceInOrbit(TimeOfDay.Instance);
        }

        private static bool TryBuildHostSnapshot(out QuotaPeriodStateSnapshot snapshot)
        {
            snapshot = default;
            if (TimeOfDay.Instance == null)
                return false;

            // The pricing window (never a deadline) of the period the crew is in now: the window
            // that period was started with (QuotaDeadlinePatch).
            snapshot = new QuotaPeriodStateSnapshot(
                QuotaDeadlinePatch.HostActivePricingWindowDays(), Lock.IsActive, Lock.LevelId, Lock.PlanetName);
            return true;
        }

        private static void Send(NetworkManager network, in QuotaPeriodStateSnapshot snapshot, ulong? clientId)
        {
            CustomMessagingManager messaging = network != null ? network.CustomMessagingManager : null;
            if (messaging == null)
                return;

            byte[] blob = QuotaPeriodStateWire.Encode(snapshot);
            using (var writer = new FastBufferWriter(sizeof(int) + blob.Length, Allocator.Temp))
            {
                try
                {
                    writer.WriteValueSafe(blob.Length);
                    writer.WriteBytesSafe(blob, blob.Length);
                    if (clientId.HasValue)
                        messaging.SendNamedMessage(QuotaPeriodStateWire.MessageName, clientId.Value, writer, NetworkDelivery.ReliableSequenced);
                    else
                        messaging.SendNamedMessageToAll(QuotaPeriodStateWire.MessageName, writer, NetworkDelivery.ReliableSequenced);
                }
                catch (Exception ex)
                {
                    _log?.LogWarning($"[QuotaProgression] Sending the quota period state failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        private static void OnPeriodStateMessage(ulong sender, FastBufferReader reader)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                if (network == null || network.IsServer || sender != NetworkManager.ServerClientId)
                    return;

                reader.ReadValueSafe(out int length);
                if (length <= 0 || length > QuotaPeriodStateWire.MaxEncodedBytes)
                {
                    WarnMalformed($"length {length}");
                    return;
                }

                byte[] blob = new byte[length];
                reader.ReadBytesSafe(ref blob, length);
                if (!QuotaPeriodStateWire.TryDecode(blob, out QuotaPeriodStateSnapshot snapshot))
                {
                    WarnMalformed("undecodable payload");
                    return;
                }

                ApplyClientPricingWindow(snapshot.DeadlineDays);
                if (Lock.Apply(snapshot.RouteActive, snapshot.RouteLevelId, snapshot.RoutePlanetName))
                {
                    _log?.LogInfo(snapshot.RouteActive
                        ? $"[QuotaProgression] Host forced the route to '{snapshot.RoutePlanetName}' (level {snapshot.RouteLevelId})."
                        : "[QuotaProgression] Host released the forced route.");
                }
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[QuotaProgression] Reading the quota period state failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>
        /// Client: the one path that applies the host's pricing window (the period-state
        /// snapshot). The rate this client last priced may rest on a stale window: a joiner priced
        /// it with vanilla's before this arrived, a firing priced it with the old period's, and a
        /// rollover's deadline sync lands before the new period's window. So it re-prices once per
        /// change, a change to 0 included (orbit only; out of orbit, the orbit-entry re-price picks
        /// it up; see QuotaDeadlinePatch).
        /// </summary>
        internal static void ApplyClientPricingWindow(int days)
        {
            if (QuotaPeriodState.ApplyHostDeadlineDays(days))
                QuotaDeadlinePatch.RepriceInOrbit(TimeOfDay.Instance);
        }

        private static void OnRegistered(NetworkManager network)
        {
            _hasLastSent = false;
            _nextBroadcastAt = 0f;
            if (network == null)
                return;

            network.OnClientConnectedCallback += OnClientConnected;

            // A client starts from nothing and takes the host's word. The host keeps its lock: it
            // may already have loaded it from the save before this latch landed.
            if (!network.IsServer)
            {
                Lock.Clear();
                QuotaPeriodState.Reset();
            }
        }

        private static void OnUnregistering(NetworkManager network)
        {
            // NetworkManager.Singleton outlives a lobby; a subscription left here would fire in the next one.
            if (!ReferenceEquals(network, null) && network != null)
                network.OnClientConnectedCallback -= OnClientConnected;

            // Session over: forget the in-memory state without touching the save. The next host
            // session reloads it from the save; a client gets it from its next host.
            Lock.Clear();
            QuotaPeriodState.Reset();
            _loadedSaveName = null;
            _rerouteOwed = false;
            _hasLastSent = false;
            _nextBroadcastAt = 0f;
        }

        /// <summary>Late joiner: the host sends the current snapshot to that client alone.</summary>
        private static void OnClientConnected(ulong clientId)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                if (network == null || !network.IsServer || clientId == network.LocalClientId)
                    return;

                if (TryBuildHostSnapshot(out QuotaPeriodStateSnapshot snapshot))
                    Send(network, snapshot, clientId);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[QuotaProgression] Sending the quota period state to client {clientId} failed: {ex.Message}");
            }
        }

        private static void LoadForCurrentSave()
        {
            string save = CurrentSaveName();
            _loadedSaveName = save ?? string.Empty;
            _rerouteOwed = false;
            LoadDeadlineWindow(save);
            if (string.IsNullOrEmpty(save))
                return;

            string stored = null;
            try
            {
                if (ES3.KeyExists(SaveKey, save))
                    stored = ES3.Load<string>(SaveKey, save, string.Empty);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[QuotaProgression] Loading the forced route from '{save}' failed: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(stored))
            {
                Lock.Clear();
                return;
            }

            if (!TryResolveRouteName(stored, out int levelId, out string planetName))
            {
                Lock.Clear();
                if (WarnedUnresolvedRoutes.Add(stored))
                    _log?.LogWarning($"[QuotaProgression] The saved forced route '{stored}' matches no installed moon; it is ignored while that moon is missing.");
                return;
            }

            if (Lock.Activate(levelId, planetName))
                _log?.LogInfo($"[QuotaProgression] Restored the forced route to '{planetName}' (level {levelId}) from '{save}'.");
        }

        private static void Persist()
        {
            string save = CurrentSaveName();
            if (string.IsNullOrEmpty(save))
                return;

            try
            {
                if (Lock.IsActive)
                    ES3.Save(SaveKey, Lock.PlanetName, save);
                else if (ES3.KeyExists(SaveKey, save))
                    ES3.DeleteKey(SaveKey, save);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[QuotaProgression] Saving the forced route to '{save}' failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Host: restores the window the running period was started with. Trusted only for the
        /// period the save loads into; a missing, malformed or other period's record is no window.
        /// </summary>
        private static void LoadDeadlineWindow(string save)
        {
            QuotaDeadlineWindowRecord record = default;
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            if (!string.IsNullOrEmpty(save) && timeOfDay != null)
            {
                try
                {
                    if (ES3.KeyExists(DeadlineWindowSaveKey, save))
                    {
                        string stored = ES3.Load<string>(DeadlineWindowSaveKey, save, string.Empty);
                        if (!QuotaDeadlineWindowRecord.TryDecode(stored, out record))
                            _log?.LogWarning($"[QuotaDeadline] Ignored a malformed saved deadline window '{stored}' in '{save}'.");
                    }
                }
                catch (Exception ex)
                {
                    record = default;
                    _log?.LogWarning($"[QuotaDeadline] Loading the deadline window from '{save}' failed: {ex.Message}");
                }

                int period = QuotaDeadlineMath.PeriodQuotaAfterRollover(timeOfDay.timesFulfilledQuota);
                record = record.For(period);
                if (record.Days > 0)
                    _log?.LogInfo($"[QuotaDeadline] Restored quota {period}'s {record.Days}-day window from '{save}'.");
            }

            QuotaDeadlinePatch.RestoreAppliedWindow(record);
        }

        /// <summary>
        /// Host: saves the running period's window beside the deadline vanilla just saved. No
        /// window removes the key.
        /// </summary>
        internal static void PersistDeadlineWindow(QuotaDeadlineWindowRecord record)
        {
            string save = CurrentSaveName();
            if (string.IsNullOrEmpty(save))
                return;

            try
            {
                if (record.Days > 0)
                    ES3.Save(DeadlineWindowSaveKey, record.Encode(), save);
                else if (ES3.KeyExists(DeadlineWindowSaveKey, save))
                    ES3.DeleteKey(DeadlineWindowSaveKey, save);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[QuotaDeadline] Saving the deadline window to '{save}' failed: {ex.Message}");
            }
        }

        private static void WarnMalformed(string detail)
        {
            if (_warnedMalformed)
                return;
            _warnedMalformed = true;
            _log?.LogWarning($"[QuotaProgression] Ignored a malformed quota period state from the host ({detail}).");
        }

        private static string CurrentSaveName()
        {
            GameNetworkManager manager = GameNetworkManager.Instance;
            return manager != null ? manager.currentSaveFileName : null;
        }

        private static IEnumerable<(int levelId, string planetName)> EnumerateLevels(SelectableLevel[] levels)
        {
            for (int i = 0; i < levels.Length; i++)
            {
                SelectableLevel level = levels[i];
                if (level != null)
                    yield return (i, level.PlanetName);
            }
        }
    }
}
