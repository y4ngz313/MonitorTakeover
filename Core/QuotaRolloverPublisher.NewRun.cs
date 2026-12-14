// QuotaRolloverPublisher.NewRun.cs — the publisher's reset on a fired crew.
//
// The publisher's single-publish latch refuses a completed-quota count at or below the last one
// it published, and the registry's save-identity check clears it only when the save changes. A
// fired crew keeps the save but starts again at quota 1 (vanilla ResetShip zeroes
// timesFulfilledQuota), so the latch is cleared here; otherwise the new run's quotas up to the old
// count publish nothing: no takeover decision, no rewards pass, no ceremony point. The reward
// ledger and the reward-screen record are cleared too, so every quota of the new run pays and
// shows again.
//
// StartOfRound.ResetShip is the hook: vanilla calls it only from the fired sequence
// (playersFiredGameOver), on every peer, right after the host's ResetSavedGameValues. This hook is
// applied by the publisher's PatchAll, outside the presentation bootstrap and outside any
// isolation, so a disabled presentation or a missing bundle still resets. The host's deadline and
// forced-route reset on the same method is QuotaDeadlinePatch.AfterResetShip, applied separately
// under its own isolation.

using System;
using HarmonyLib;
using Y4NGZCompany.Core;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static partial class QuotaRolloverPublisher
    {
        /// <summary>
        /// A fired crew starts a new run. Every peer forgets its takeover bookkeeping for the old
        /// run (the rollover dedup and the presentation gate) and its reward-screen record (the
        /// last quota shown and any pending or queued screen). The host also clears the publish
        /// latch and any staged objective outcome, the registry's recorded payload, ceremony
        /// points and reward ledger, and the saved last announced quota, so the new run's quotas
        /// are published, decided, paid and shown again. Each step runs in its own try, so one
        /// that throws does not skip the others.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ResetShip))]
        [HarmonyPostfix]
        private static void AfterResetShip(StartOfRound __instance)
        {
            bool isHost = __instance != null && __instance.IsServer;
            try
            {
                Patches.ResetQuotaRolloverGuard();
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogWarning(
                    $"[QuotaRollover] Clearing the rollover dedup and presentation gate for the fired crew failed: {ex.GetType().Name}: {ex.Message}; "
                    + "the new run's first quotas may be refused as duplicates.");
            }

            try
            {
                QuotaUnlockAnnouncement.ResetForNewRun(isHost);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogWarning(
                    $"[QuotaRollover] Clearing the reward-screen record for the fired crew failed: {ex.GetType().Name}: {ex.Message}; "
                    + "the new run's reward screens up to the fired run's last quota may not show.");
            }

            if (!isHost)
                return;

            try
            {
                QuotaRolloverNotifications.ResetRunState();
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogWarning(
                    $"[QuotaRollover] Clearing the publish latch for the fired crew failed: {ex.GetType().Name}: {ex.Message}; "
                    + "the new run's quotas up to the fired run's last quota may not publish.");
            }

            try
            {
                QuotaProgressionRegistry.ResetForNewRun();
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogWarning(
                    $"[QuotaRollover] Clearing the registry's run state for the fired crew failed: {ex.GetType().Name}: {ex.Message}; "
                    + "the new run's quotas may read as already decided and paid.");
            }

            ModuleLog.Takeover.LogInfo(
                "[QuotaRollover] The crew was fired: a new run starts at quota 1. The rollover latch, "
                + "the recorded takeover decision, the ceremony points, the reward ledger and the reward-screen "
                + "record are cleared, except any step a Warning above names; with all of them cleared, every quota pays and shows again.");
        }
    }
}
