using Y4NGZCore.Modules.Quota;
using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// Host-authoritative debug path for replaying a completed-quota takeover.
    /// This deliberately does not call the vanilla quota RPC, which also changes
    /// credits, overtime, and the next quota target.
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class QuotaTakeoverDebugController : MonoBehaviour
    {
        private const string ForceQuotaMessage = "Y4NGZCompany.ForceQuotaCompletion.v1";

        private static QuotaTakeoverDebugController _instance;
        private NetworkManager _registeredNetworkManager;
        private int _nextSequence = 1;
        private int _lastAppliedSequence = -1;
        private bool _takeoverQueuedUntilOrbit;
        private int _queuedCompletedQuota;
        private float _nextQueuedBroadcastAt;

        internal static void EnsureAttached(GameObject owner)
        {
            if (_instance != null || owner == null)
                return;

            _instance = owner.GetComponent<QuotaTakeoverDebugController>()
                ?? owner.AddComponent<QuotaTakeoverDebugController>();
        }

        /// <summary>
        /// Every result carries a short player-readable <paramref name="reason"/>, so
        /// the DebugTools control can say why nothing happened instead of a bare Unavailable.
        /// </summary>
        internal static Y4NGZCompany.Core.ForcedQuotaCompletionResult ForceCompletedQuota(int completedQuota, out string reason)
        {
            if (completedQuota < 1 || completedQuota > 99)
            {
                reason = "Enter a completed quota from 1 to 99.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.InvalidQuota;
            }
            // This controller is attached even when the presentation never started, and
            // forcing a quota there would change the quota count for nothing; it touches no state.
            if (!TakeoverBootstrap.PresentationActive)
            {
                reason = TakeoverBootstrap.PresentationUnavailableReason;
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.Unavailable;
            }

            QuotaTakeoverDebugController controller = _instance;
            if (controller == null)
            {
                reason = "The forced-quota debug controller is not attached.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.Unavailable;
            }
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening)
            {
                reason = "No game is running; host a lobby first.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.Unavailable;
            }
            if (!network.IsServer)
            {
                reason = "Only the host can force a completed quota.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.HostOnly;
            }
            if (StartOfRound.Instance == null || TimeOfDay.Instance == null)
            {
                reason = "The ship is not loaded yet.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.NotInRound;
            }
            if (TakeoverManager.IsActive
                || QuotaTakeoverHandoff.QuotaJustCompleted
                || QuotaPresentationGate.HasCeremonyOnlyPending)
            {
                reason = TakeoverManager.IsActive
                    ? "A monitor takeover is running."
                    : "A quota takeover or rewards ceremony is already waiting for orbit.";
                return Y4NGZCompany.Core.ForcedQuotaCompletionResult.Busy;
            }

            controller.TryRegisterMessages();

            int sequence = controller._nextSequence++;
            bool startImmediately = IsStableOrbit();

            // Set only the completed-quota counter. The normal quota target, deadline,
            // overtime bonus, and terminal credits are intentionally left untouched.
            TimeOfDay.Instance.timesFulfilledQuota = completedQuota;
            Y4NGZCompany.Core.QuotaProgressionRegistry.OnQuotaCompleted();
            bool takeover = Y4NGZCompany.Core.QuotaProgressionRegistry.ShouldPlayTakeover(completedQuota);
            // Clients hear about the completion before the host applies it, because a
            // quota with its takeover off runs the ceremony during the apply: the replay tag
            // must already be on every client when that announcement arrives.
            controller.SendForcedCompletion(sequence, completedQuota, startImmediately);
            controller.ApplyForcedCompletion(sequence, completedQuota, startImmediately);

            string what = takeover ? "takeover" : "ceremony, if any (its Mode has no takeover),";
            reason = startImmediately
                ? $"Quota {completedQuota} {what} started."
                : $"Quota {completedQuota} {what} queued until the ship next reaches orbit.";
            TakeoverBootstrap.Log.LogInfo($"[QuotaDebug] Forced completed quota {completedQuota}; {reason}");

            return startImmediately
                ? Y4NGZCompany.Core.ForcedQuotaCompletionResult.StartedImmediately
                : Y4NGZCompany.Core.ForcedQuotaCompletionResult.QueuedUntilOrbit;
        }

        internal static bool ConsumeQueuedSkipOrbitDelay()
        {
            if (_instance == null || !_instance._takeoverQueuedUntilOrbit)
                return false;

            _instance._takeoverQueuedUntilOrbit = false;
            _instance._queuedCompletedQuota = 0;
            return true;
        }

        internal static void ResetPending()
        {
            QuotaUnlockAnnouncement.ClearDebugReplay();

            if (_instance == null)
                return;

            bool hadQueuedDebugTakeover = _instance._takeoverQueuedUntilOrbit;
            _instance._takeoverQueuedUntilOrbit = false;
            _instance._queuedCompletedQuota = 0;
            if (hadQueuedDebugTakeover)
            {
                QuotaTakeoverHandoff.QuotaJustCompleted = false;
            }
        }

        private static bool IsStableOrbit()
        {
            StartOfRound start = StartOfRound.Instance;
            return start != null
                && start.inShipPhase
                && !start.shipHasLanded
                && !start.travellingToNewLevel
                && !start.beganLoadingNewLevel
                && (RoundManager.Instance == null || !RoundManager.Instance.dungeonIsGenerating);
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this);
                return;
            }

            _instance = this;
            TryRegisterMessages();
        }

        private void Update()
        {
            TryRegisterMessages();

            NetworkManager network = NetworkManager.Singleton;
            if (!_takeoverQueuedUntilOrbit || _queuedCompletedQuota <= 0
                || network?.IsServer != true
                || Time.realtimeSinceStartup < _nextQueuedBroadcastAt)
            {
                return;
            }

            // Repeat only the queued state. Existing peers ignore the sequence;
            // a late joiner receives it before the ship next reaches orbit. Its takeover
            // decision comes separately, on connect and again at the host's orbit step.
            _nextQueuedBroadcastAt = Time.realtimeSinceStartup + 2f;
            SendForcedCompletion(
                _lastAppliedSequence,
                _queuedCompletedQuota,
                startImmediately: false);
        }

        private void OnDestroy()
        {
            UnregisterMessages();
            if (_instance == this)
                _instance = null;
        }

        private void TryRegisterMessages()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening || network.CustomMessagingManager == null)
                return;
            if (ReferenceEquals(network, _registeredNetworkManager))
                return;

            UnregisterMessages();
            _nextSequence = 1;
            _lastAppliedSequence = -1;
            _takeoverQueuedUntilOrbit = false;
            _queuedCompletedQuota = 0;
            network.CustomMessagingManager.RegisterNamedMessageHandler(
                ForceQuotaMessage,
                OnForcedCompletionMessage);
            _registeredNetworkManager = network;
        }

        private void UnregisterMessages()
        {
            if (_registeredNetworkManager?.CustomMessagingManager != null)
            {
                try
                {
                    _registeredNetworkManager.CustomMessagingManager
                        .UnregisterNamedMessageHandler(ForceQuotaMessage);
                }
                catch
                {
                    // Expected when the manager is already shutting down or the handler never registered.
                }
            }

            _registeredNetworkManager = null;
        }

        private void SendForcedCompletion(int sequence, int completedQuota, bool startImmediately)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.IsServer != true || network.CustomMessagingManager == null)
                return;

            using (var writer = new FastBufferWriter(sizeof(int) * 2 + sizeof(bool), Allocator.Temp))
            {
                writer.WriteValueSafe(sequence);
                writer.WriteValueSafe(completedQuota);
                writer.WriteValueSafe(startImmediately);
                network.CustomMessagingManager.SendNamedMessageToAll(ForceQuotaMessage, writer);
            }
        }

        private void OnForcedCompletionMessage(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId != NetworkManager.ServerClientId)
                return;

            reader.ReadValueSafe(out int sequence);
            reader.ReadValueSafe(out int completedQuota);
            reader.ReadValueSafe(out bool startImmediately);
            ApplyForcedCompletion(sequence, completedQuota, startImmediately);
        }

        private void ApplyForcedCompletion(int sequence, int completedQuota, bool startImmediately)
        {
            if (sequence <= _lastAppliedSequence || completedQuota < 1 || completedQuota > 99)
                return;
            // A peer whose presentation is off runs no forced takeover and leaves its quota
            // state alone.
            if (!TakeoverBootstrap.PresentationActive)
                return;
            _lastAppliedSequence = sequence;

            if (TimeOfDay.Instance != null)
                TimeOfDay.Instance.timesFulfilledQuota = completedQuota;

            QuotaUnlockAnnouncement.PrepareDebugReplay(completedQuota);
            // The same per-quota arming a real rollover does. The host owes either a
            // takeover or a ceremony-only step at orbit; a client always arms and, unless the
            // host's decision for this completion has arrived, waits at orbit for it.
            NetworkManager network = NetworkManager.Singleton;
            bool isHost = network != null && network.IsServer;
            bool owesOrbitStep = Patches.ArmQuotaPresentation(completedQuota, "debug") || isHost;

            _takeoverQueuedUntilOrbit = !startImmediately && owesOrbitStep;
            _queuedCompletedQuota = _takeoverQueuedUntilOrbit ? completedQuota : 0;
            _nextQueuedBroadcastAt = Time.realtimeSinceStartup + 2f;
            if (startImmediately && owesOrbitStep)
            {
                if (!Patches.TryStartPendingTakeover(
                        skipOrbitDelay: true,
                        debugForced: true))
                    QuotaUnlockAnnouncement.ClearDebugReplay();
            }
        }
    }
}
