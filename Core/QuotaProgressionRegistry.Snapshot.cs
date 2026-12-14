using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Y4NGZCore.Lifecycle;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Quota;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    // The Employee File's quota facts (Y4NGZCore's QuotaStatusSnapshot): the host's publish and send, a client's
    // receive, and the clears. The rules live in the engine-free QuotaStatusFacts, QuotaStatusWire and QuotaStatusLines.
    internal static partial class QuotaProgressionRegistry
    {
        /// <summary>
        /// Host, beside every gate snapshot: publishes the quota facts locally and sends the same facts to every
        /// client. Nothing is published or sent without a game state or on a challenge-moon save. A throw here warns
        /// once and leaves the rest of the gate snapshot's work to run.
        /// </summary>
        private static void SendQuotaStatus(CustomMessagingManager manager)
        {
            try
            {
                TimeOfDay time = TimeOfDay.Instance;
                StartOfRound round = StartOfRound.Instance;
                bool hasGameState = time != null && round != null;
                bool isChallengeFile = hasGameState && round.isChallengeFile;
                int completed = hasGameState ? time.timesFulfilledQuota : 0;
                int quota = QuotaStatusFacts.NextQuota(completed);
                bool progressionEnabled = ProgressionEnabled;
                bool hasSection = Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone) && milestone != null;

                var unlocks = new List<string>();
                var grants = new List<string>();
                if (hasGameState && !isChallengeFile && progressionEnabled)
                {
                    // The forced-route moon resolves as the reward screen resolves it.
                    QuotaMilestoneSummary summary = GetMilestoneSummary(quota);
                    string planetName = string.Empty;
                    if (summary != null && !string.IsNullOrWhiteSpace(summary.ForcedRouteName))
                        TakeoverRoutePolicy.TryResolveRouteName(summary.ForcedRouteName, out _, out planetName);
                    QuotaStatusLines.NextLines(quota, summary, progressionEnabled, QuotaRewardPayability.Current(), planetName, unlocks, grants);
                }

                if (!QuotaStatusFacts.TryMake(hasGameState, isChallengeFile, completed, progressionEnabled,
                        hasSection, hasSection ? milestone.Mode.Value : default, hasSection ? milestone.Name.Value : null,
                        unlocks, grants, out QuotaStatusFacts facts))
                    return;

                QuotaStatusSnapshot.Publish(
                    facts.Quota, facts.QuotaName, facts.ShowsNext, facts.UnlockCount, facts.Unlocks, facts.GrantCount, facts.Grants);
                byte[] blob = QuotaStatusWire.Encode(in facts);
                using (var writer = new FastBufferWriter(sizeof(int) + QuotaStatusWire.MaxEncodedBytes, Allocator.Temp))
                {
                    writer.WriteValueSafe(blob.Length);
                    writer.WriteBytesSafe(blob, blob.Length);
                    manager.SendNamedMessageToAll(QuotaStatusWire.MessageName, writer, NetworkDelivery.ReliableSequenced);
                }
            }
            catch (Exception ex)
            {
                ModuleDiagnostics.WarnOnce("quota.status.send",
                    $"[QuotaProgression] Sending the quota status failed: {ex.GetType().Name}: {ex.Message}; the Employee File QUOTA block keeps its last facts on every peer.");
            }
        }

        /// <summary>
        /// Client: applies the host's quota facts. A bad message keeps the facts this peer had and warns once.
        /// </summary>
        private static void OnQuotaStatusMessage(ulong sender, FastBufferReader reader)
        {
            if (!QuotaStatusWire.ShouldRead(NetworkManager.Singleton?.IsServer == true, sender, NetworkManager.ServerClientId))
                return;
            try
            {
                reader.ReadValueSafe(out int length);
                // The cap is checked before the array exists, so a corrupt length allocates nothing.
                if (QuotaStatusWire.AcceptsLength(length) && length <= reader.Length - reader.Position)
                {
                    var blob = new byte[length];
                    reader.ReadBytesSafe(ref blob, length);
                    if (QuotaStatusWire.TryApply(blob))
                        return;
                }
            }
            catch (Exception)
            {
                // A buffer too short for its length lands here, with the same answer as a bad blob.
            }
            ModuleDiagnostics.WarnOnce("quota.status.decode",
                "[QuotaProgression] Dropped a malformed quota status message from the host; the Employee File QUOTA block keeps its last facts.");
        }

        /// <summary>Empties the quota facts: in a new lobby, when the crew is fired and on a local disconnect.</summary>
        internal static void ClearQuotaStatus() => QuotaStatusSnapshot.Clear();

        /// <summary>Clears the quota facts on every peer when the crew is fired and when this peer disconnects.</summary>
        internal static void SubscribeQuotaStatusClears()
        {
            RoundEvents.Subscribe(RoundEvent.RunReset, ModuleHarmonyIds.MonitorTakeover, 0, "QuotaStatusSnapshot.Clear", ClearQuotaStatus);
            RoundEvents.Subscribe(RoundEvent.Disconnected, ModuleHarmonyIds.MonitorTakeover, 0, "QuotaStatusSnapshot.Clear", ClearQuotaStatus);
        }
    }
}
