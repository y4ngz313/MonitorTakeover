// Patches.cs — LGUMonitorTakeover
//
// Rollover detection (two legs, one handler, one dedup):
//   1a. QuotaRolloverFinalized subscriber → the host-authoritative leg. An event
//       subscription, not a patch, so the publisher is the only detector on
//       TimeOfDay.SetNewProfitQuota.
//   1b. TimeOfDay.SyncNewProfitQuotaClientRpc postfix → every peer. A patch, because the
//       rollover event is host-only and not networked, so this is the only thing
//       giving a client the takeover flag at all.
//
// Harmony patches (1b included), applied by TakeoverBootstrap only when the takeover is
// enabled and its bundle loaded:
//   2. StartOfRound.SetShipReadyToLand → trigger takeover if a flag is set, or (host)
//      run the rewards ceremony of a quota whose takeover is turned off; (client) a
//      takeover starts only on the host's decision for it, waiting at orbit until it arrives
//   3. GameNetworkManager.Disconnect, StartOfRound.ShipLeave, ShipLeaveAutomatically
//      → emergency safety restore so HUD/lights are never permanently broken
//   4. GameNetworkManager.ResetSavedGameValues → every peer: reset the rollover dedup and
//      presentation gate, restore any takeover, release monitor leases, drop a queued
//      debug completion

using System;
using Y4NGZCore.Modules.Quota;
using HarmonyLib;
using Unity.Netcode;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class Patches
    {
        // ── Leg 1a: Quota completion — host-authoritative, via the rollover event ──
        //
        // QuotaRolloverPublisher's postfix is the one detector on TimeOfDay.SetNewProfitQuota;
        // this handler subscribes to the event it publishes rather than patching the method a
        // second time. What this buys and what it costs:
        //
        //   * Position. The event publishes below Priority.Last, i.e. after the quota-overhaul
        //     rewrite in MoonContractPatches. Nothing downstream of here reads the quota
        //     target — the flags are consumed much later at SetShipReadyToLand.
        //
        //   * Gating. The publisher bails only on a listening non-server, so it runs on the
        //     server and on a process whose
        //     NetworkManager is absent or not listening. SetNewProfitQuota is itself
        //     server-only.
        //
        //   * Redundancy on the host. On any listening host the loopback of
        //     SyncNewProfitQuotaClientRpc (leg 1b) claims the dedup key while SetNewProfitQuota
        //     is still on the stack, so this leg is a suppressed duplicate there.
        //
        //   * The one behavioural coupling, stated correctly. The publisher latches
        //     on CompletedQuotaCount and refuses a count it has already published. If it ever
        //     suppresses, this leg does not run.
        //
        //     What covers that is leg 1b, and leg 1b covers every case that can actually occur:
        //     Lethal Company has no "playing but not networked" state — singleplayer is a
        //     listening host (StartHost), so the loopback ClientRpc fires there exactly as it
        //     does in a lobby. A genuinely non-listening process is the main menu or the
        //     off-engine harness, and neither rolls a quota over.
        //
        //     The latch reset does not cover it. QuotaRolloverNotifications.ResetRunState() is
        //     called from QuotaProgressionRegistry.Tick on a save-identity change, which returns
        //     when the NetworkManager is null, not listening, or has no CustomMessagingManager,
        //     and from QuotaRolloverPublisher.AfterResetShip, which only a lobby's firing
        //     sequence reaches. Neither reaches a non-listening process.
        //
        // Leg 1b below is NOT converged and must not be: QuotaRolloverFinalized is host-only
        // and not networked, so it is the only thing that gives a non-host peer any of this
        // state. Deleting it would silently remove the takeover for every client in the lobby.
        internal static void OnQuotaRolloverFinalized(QuotaRolloverFinalized rollover)
        {
            HandleQuotaRollover("server");
        }

        private static bool _rolloverSubscribed;

        /// <summary>
        /// Subscribe the host leg to the single quota-rollover event. Idempotent, and called
        /// from <c>TakeoverBootstrap.Initialize</c> only when the takeover is enabled and its
        /// bundle loaded, so a config-disabled takeover arms nothing.
        /// </summary>
        internal static void EnsureRolloverSubscription()
        {
            if (_rolloverSubscribed)
                return;

            _rolloverSubscribed = true;
            QuotaRolloverNotifications.QuotaRolloverFinalized += OnQuotaRolloverFinalized;
        }

        // ── Patch 1b: Quota sync — ALL clients ────────────────────────────────
        // SyncNewProfitQuotaClientRpc is a ClientRpc called by SetNewProfitQuota.
        // It arrives on every connected client BEFORE AllPlayersHaveRevivedClientRpc
        // (Unity Netcode preserves FIFO order for reliable RPCs). Setting the flag
        // here means all clients have it set by the time SetShipReadyToLand runs.
        // This provides full multiplayer support with no custom networking code.
        [HarmonyPatch(typeof(TimeOfDay), "SyncNewProfitQuotaClientRpc")]
        [HarmonyPostfix]
        static void OnSyncNewProfitQuotaClientRpc()
        {
            HandleQuotaRollover("client");
        }

        // ── Rollover side effects: exactly once per rollover per peer ──────────
        // Everything except the server-only registry call is routed through here; see
        // QuotaRolloverDedup for why one rollover fires two hooks on the host.
        private static readonly QuotaRolloverDedup RolloverDedup = new QuotaRolloverDedup();

        internal static void ResetQuotaRolloverGuard()
        {
            RolloverDedup.Reset();
            // Before any ForceRestore on the same path, so a disconnect or a save reset
            // never fires the ceremony point of a takeover it is tearing down.
            QuotaPresentationGate.Reset();
            // The fired-crew reset of the registry's recorded payload and ceremony points
            // is QuotaRolloverPublisher's ResetShip hook, which runs whether or not the
            // presentation does; a new lobby or save gets them from the registry's own Tick.
        }

        private static void HandleQuotaRollover(string source)
        {
            string key;
            int completedQuota = -1;
            try
            {
                completedQuota = TimeOfDay.Instance != null ? TimeOfDay.Instance.timesFulfilledQuota : -1;
                key = QuotaRolloverDedup.BuildKey(
                    Y4NGZCore.Saves.SaveFiles.CurrentSaveName(),
                    completedQuota);
            }
            catch (System.Exception ex)
            {
                // Fail open: a rollover that cannot be keyed is processed rather than risking
                // a latched key that silences every later rollover.
                TakeoverBootstrap.Log.LogWarning($"[LGUMonitorTakeover] Quota rollover key failed: {ex.Message}");
                key = null;
            }

            if (!RolloverDedup.TryClaim(key))
            {
                TakeoverBootstrap.Log.LogInfo(
                    $"[LGUMonitorTakeover] Duplicate quota rollover hook ({source}) suppressed for '{key}'.");
                return;
            }

            ArmQuotaPresentation(completedQuota, source);
        }

        /// <summary>
        /// Arms the takeover for one completed quota, shared by both rollover legs and the
        /// debug completion. Host: from the decision in its payload for that quota
        /// (<see cref="QuotaProgressionRegistry.ShouldPlayTakeover"/>); false arms nothing and
        /// owes the rewards ceremony at orbit instead; a leg that runs before the registry builds
        /// this rollover's payload arms from the previous one, and the registry's decision then
        /// moves the gate to match. Client: always armed provisionally, because a payload it
        /// already holds may predate this completion; only the host's decision received after
        /// the arm confirms or clears it (<see cref="OnClientTakeoverDecision"/>).
        /// Returns whether the takeover flag is armed.
        /// </summary>
        internal static bool ArmQuotaPresentation(int completedQuota, string source)
        {
            int quota = Math.Max(0, completedQuota);
            NetworkManager network = NetworkManager.Singleton;
            bool isHost = network != null && network.IsServer;
            bool playTakeover = !isHost || QuotaProgressionRegistry.ShouldPlayTakeover(quota);
            if (QuotaPresentationGate.Arm(quota, playTakeover, isHost))
            {
                TakeoverBootstrap.Log.LogInfo($"[LGUMonitorTakeover] Quota fulfilled ({source}) — takeover queued.");
                return true;
            }

            TakeoverBootstrap.Log.LogInfo(
                $"[LGUMonitorTakeover] Quota {quota} fulfilled ({source}) — its Mode has no takeover; "
                + "its ceremony, if any, runs at orbit.");
            return false;
        }

        // ── Patch 2: Orbit return → launch takeover ───────────────────────────
        // SetShipReadyToLand is private but Harmony patches it by name fine.
        // It is called on ALL clients from AllPlayersHaveRevivedClientRpc's Execute
        // stage. Patch 1b ensures the flag is set on all clients before this fires,
        // so the takeover sequence runs for every player simultaneously.
        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        [HarmonyPostfix]
        static void OnSetShipReadyToLand(StartOfRound __instance)
        {
            bool debugForce = false;
            debugForce = QuotaTakeoverDebugController.ConsumeQueuedSkipOrbitDelay();
            bool started = TryStartPendingTakeover(
                skipOrbitDelay: debugForce,
                debugForced: debugForce);
            if (debugForce && !started)
                QuotaUnlockAnnouncement.ClearDebugReplay();
        }

        /// <summary>
        /// The orbit step. Returns whether it started, ran or (client) is waiting on a quota
        /// presentation step; false only when nothing was owed or the takeover could not start.
        /// </summary>
        internal static bool TryStartPendingTakeover(
            bool skipOrbitDelay = false,
            bool debugForced = false)
        {
            NetworkManager network = NetworkManager.Singleton;
            bool isHost = network != null && network.IsServer;

            int currentQuota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;

            // The host starts or skips only on a decision recorded for the quota it owes.
            // The rollover recorded it; when no payload holds one (that publish was refused), the
            // registry decides now, records and sends it, and the gate moves to match before the
            // two branches below read it.
            if (isHost && QuotaPresentationGate.TryGetHostPending(currentQuota, out int pendingQuota))
                QuotaProgressionRegistry.EnsureHostDecision(pendingQuota);

            // A quota whose takeover is off gets its ceremony here, at orbit, where the
            // takeover would have started. Both SetShipReadyToLand and the debug control reach it.
            if (isHost && QuotaPresentationGate.TryTakeCeremonyOnly(out int ceremonyQuota))
            {
                RunHostCeremonyOnly(ceremonyQuota);
                return true;
            }

            if (!QuotaPresentationGate.TryTakeArmed(currentQuota, out int quota, out bool hostConfirmed))
                return false;

            // The host acts on the gate, which already holds the decision its payload
            // recorded for this quota; it never re-reads config here. A client starts only on the
            // host's decision for this completion received since it armed. Without one it waits:
            // the host's own orbit step re-sends that decision, and OnClientTakeoverDecision acts
            // on it.
            if (!isHost && !hostConfirmed)
            {
                QuotaPresentationGate.AwaitDecision(quota, skipOrbitDelay);
                TakeoverBootstrap.Log.LogInfo(
                    $"[LGUMonitorTakeover] Quota {quota}: waiting for the host's takeover decision before starting.");
                return true;
            }

            // The takeover's end reaches the reward screen and the ceremony point only through
            // QuotaUnlockAnnouncement's OnTakeoverEnded subscription, and a client receives the host's
            // screen through its named-message handler. It is created at plugin load and can be destroyed
            // before the first takeover, so each takeover start ensures it, as it ensures the manager.
            TakeoverManager.EnsureInstance();
            QuotaUnlockAnnouncement.EnsureInstance();
            if (TakeoverManager.Instance == null)
                return false;

            if (isHost)
                QuotaPresentationGate.OnHostTakeoverStarted(quota);
            TakeoverBootstrap.Log.LogInfo("[LGUMonitorTakeover] Starting takeover coroutine.");
            TakeoverManager.Instance.BeginTakeover(skipOrbitDelay);
            return true;
        }

        /// <summary>
        /// Host, at orbit, for a completed quota whose takeover is off. Re-sends the
        /// payload as a takeover start would (late joiners get the v3 state), then runs the
        /// rewards ceremony and its ceremony point through the path a takeover's end uses. No
        /// takeover starts.
        /// </summary>
        private static void RunHostCeremonyOnly(int quota)
        {
            TakeoverBootstrap.Log.LogInfo(
                $"[LGUMonitorTakeover] Quota {quota}'s Mode has no takeover; running its ceremony, if any, without a takeover.");
            QuotaProgressionRegistry.PrepareHostCeremonyPayload();
            QuotaUnlockAnnouncement.RunHostCeremony(quota);
        }

        /// <summary>
        /// Client, for every host payload (the rollover, a debug completion, the host's
        /// orbit step, the late-join replay): the host's takeover decision for that completed
        /// quota. It confirms or clears an arm still held for that quota. A takeover waiting at
        /// orbit for it starts on a true and is dropped on a false. The wait lasts only while the
        /// host can still be presenting that quota: it is dropped by the host's ceremony
        /// announcement and when the ship next leaves, and a decision that lands after the ship
        /// left orbit is dropped too.
        /// </summary>
        internal static void OnClientTakeoverDecision(int quota, bool playTakeover)
        {
            // A client receives the host's reward screen only through QuotaUnlockAnnouncement's
            // named-message handler. Every host payload reaches this entry first (the rollover, the
            // host's orbit-step re-send just before a no-takeover quota's screen, the late-join
            // replay), so a lost object is recreated here; with the presentation off nothing is created.
            if (TakeoverBootstrap.PresentationActive)
                QuotaUnlockAnnouncement.EnsureInstance();

            if (QuotaPresentationGate.OnPayloadDecision(quota, playTakeover))
            {
                TakeoverBootstrap.Log?.LogInfo(
                    $"[LGUMonitorTakeover] The host skips the quota {quota} takeover (its Mode has no takeover); "
                    + "its ceremony, if any, shows at orbit instead.");
            }
            if (!QuotaPresentationGate.TryTakeAwaiting(quota, out bool skipOrbitDelay))
                return;

            StartOfRound round = StartOfRound.Instance;
            if (!playTakeover || round == null || !round.inShipPhase)
            {
                TakeoverBootstrap.Log?.LogInfo(playTakeover
                    ? $"[LGUMonitorTakeover] Quota {quota}: the host's takeover decision arrived after the ship left orbit; no takeover."
                    : $"[LGUMonitorTakeover] Quota {quota} takeover skipped: the host's Mode for it has no takeover.");
                return;
            }

            TakeoverManager.EnsureInstance();
            if (TakeoverManager.Instance == null)
                return;
            TakeoverBootstrap.Log?.LogInfo(
                $"[LGUMonitorTakeover] Quota {quota}: the host's takeover decision arrived; starting takeover coroutine.");
            TakeoverManager.Instance.BeginTakeover(skipOrbitDelay);
        }

        /// <summary>
        /// Called when a running takeover ends without reaching
        /// <see cref="TakeoverManager.OnTakeoverEnded"/>: from <see cref="TakeoverManager.ForceRestore"/>
        /// and from the sequence's bail when the ship left orbit during the start delay. A quota
        /// takeover the host started still owes its ceremony point, once, so a ForceRoute still
        /// activates; disconnect and save reset clear the gate first, so they owe nothing.
        /// </summary>
        internal static void OnTakeoverAbandoned()
        {
            if (!QuotaPresentationGate.TryTakeHostTakeover(out int quota))
                return;
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;
            QuotaProgressionRegistry.RaiseHostCeremonyPoint(quota);
        }

        // ── Safety patches: restore state on disconnect / premature ship leave ─
        // These guarantee the HUD and lights are never permanently broken if the
        // takeover is interrupted mid-sequence (crash, host disconnect, fast-travel).

        [HarmonyPatch(typeof(GameNetworkManager), "Disconnect")]
        [HarmonyPostfix]
        static void OnDisconnect()
        {
            ResetQuotaRolloverGuard();
            TakeoverManager.Instance?.ForceRestore("disconnect");
            QuotaUnlockAnnouncement.ResetForDisconnect();
            // ForceRestore releases the wall through the active flag, but only if a
            // takeover was running and only for leases whose handles this manager still holds.
            // A disconnect ends every presentation regardless, so sweep by owner too.
            TakeoverMonitorOwnership.ResetForNewSession("disconnect");
            QuotaTakeoverDebugController.ResetPending();
            // After ForceRestore released the takeover's captured clips. Aborts and
            // disposes every in-flight audio load and forgets this session's selection, whether
            // or not a takeover manager exists.
            TakeoverAudioOverrides.Reset("disconnect");
        }

        [HarmonyPatch(typeof(StartOfRound), "ShipLeave")]
        [HarmonyPostfix]
        static void OnShipLeave()
        {
            // A client's orbit wait belongs to the orbit the ship just left.
            QuotaPresentationGate.DropAwaiting();
            TakeoverManager.Instance?.ForceRestore("ShipLeave");
        }

        [HarmonyPatch(typeof(StartOfRound), "ShipLeaveAutomatically")]
        [HarmonyPostfix]
        static void OnShipLeaveAutomatically()
        {
            QuotaPresentationGate.DropAwaiting();
            TakeoverManager.Instance?.ForceRestore("ShipLeaveAutomatically");
        }

        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.ResetSavedGameValues))]
        [HarmonyPostfix]
        static void OnResetSavedGameValues()
        {
            ResetQuotaRolloverGuard();
            // Clear the takeover's own state BEFORE sweeping the leases, the same order
            // OnDisconnect uses. The active flag is edge-triggered: sweeping first would drop
            // the wall lease while the flag stayed true, so the eventual `= false` would be a
            // no-op edge and nothing would ever re-claim. ForceRestore is a no-op when no
            // takeover is running.
            TakeoverManager.Instance?.ForceRestore("reset saved game values");
            TakeoverMediaNoticeHub.DropPendingTips();
            TakeoverMonitorOwnership.ResetForNewSession("reset saved game values");
            QuotaTakeoverDebugController.ResetPending();
        }
    }
}
