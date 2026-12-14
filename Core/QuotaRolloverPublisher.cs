// QuotaRolloverPublisher.cs — the one place a quota rollover becomes an event.
//
// Host-only. Its postfix runs after every Y4NGZ postfix on TimeOfDay.SetNewProfitQuota, so
// QuotaRolloverFinalized is published once per rollover with the values the crew actually gets,
// and every consumer reads the payload instead of the game. A call that did not advance
// timesFulfilledQuota (another mod skipped the rollover) publishes nothing and leaves the staged
// outcome staged.
//
// ── Assembly ownership: MONITOR TAKEOVER ────────────────────────────────────────────────────
//
// This file ships with Y4NGZMonitorTakeover, is patched under
// ModuleHarmonyIds.MonitorTakeover from MonitorTakeoverPlugin.Initialize, and logs on
// ModuleLog.Takeover. Its namespace is Y4NGZCompany.ShipSystems.Takeover.
//
// The publisher is part of progression, not presentation. MonitorTakeoverPlugin patches it next
// to the unconditional QuotaProgressionRegistry initialization, outside TakeoverBootstrap. A
// disabled presentation or missing bundle therefore cannot silence milestone rewards. Because
// the source exists in only this assembly and only this plugin patches it, a full-stack install
// has exactly one publisher; because it travels with the registry, Core + Monitor Takeover has
// one too.
//
// Contracted can stage its objective delta through Y4NGZCore before the rollover. This
// publisher consumes that neutral slot when Contracted is present and naturally publishes a zero
// delta when it is absent; no feature-assembly reference is introduced in either direction.
//
// The run boundary the single-publish latch needs on the same save, a fired crew, is hooked by
// this same class on StartOfRound.ResetShip (QuotaRolloverPublisher.NewRun.cs), applied by the
// same PatchAll as the publisher, outside any isolation. That half lives in its own file because
// the off-engine harness compiles this one against stubs that know nothing of StartOfRound or
// the takeover.

using HarmonyLib;
using Unity.Netcode;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// Captures the before-values of a rollover and publishes the finalized payload.
    /// </summary>
    [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SetNewProfitQuota))]
    internal static partial class QuotaRolloverPublisher
    {
        /// <summary>
        /// The publish postfix's Harmony priority: strictly below every other Y4NGZ postfix on
        /// this method, so it is provably last.
        ///
        /// <para><b>It is a bare integer, and it is deliberately not <c>Priority.Last - 1</c>.</b>
        /// <c>Priority.Last</c> is <c>0</c>, so <c>Priority.Last - 1</c> is <c>-1</c> — and
        /// <c>-1</c> is HarmonyX's <em>unset</em> sentinel: it is what
        /// <c>new HarmonyMethod().priority</c> defaults to, and <c>Patch</c>'s constructor maps
        /// it back to <see cref="Priority.Normal"/> (400). Writing <c>Priority.Last - 1</c> here
        /// therefore does the opposite of what it reads like: it puts this postfix at Normal,
        /// tied with every Normal postfix and <em>ahead</em> of Contracted's quota rewrite at
        /// Last (0), so <see cref="QuotaRolloverFinalized.ProfitQuotaAfter"/> would carry
        /// vanilla's next target rather than the one the crew actually gets. Verified against
        /// HarmonyX 2.10.2, the version this plugin builds with.</para>
        ///
        /// <para><b>Why not <c>[HarmonyAfter]</c>.</b> It keys on the <em>owner</em> ID, and
        /// every patch in this plugin shares one <c>Harmony</c> instance created in
        /// <c>MonitorTakeoverPlugin.Awake</c> and handed to each bootstrap. Naming that ID would
        /// order this patch after itself and discriminate nothing.</para>
        ///
        /// <para>Any value strictly below <c>0</c> other than <c>-1</c> would do; <c>-10</c>
        /// leaves room for a future hook that must sit between the rewrite and this publish.</para>
        /// </summary>
        private const int PublishPriority = -10;

        /// <summary>What <see cref="Prefix"/> records for the <see cref="Postfix"/> of the same call.</summary>
        internal readonly struct RolloverBefore
        {
            internal RolloverBefore(int profitQuota, int quotaFulfilled, int timesFulfilledQuota)
            {
                ProfitQuota = profitQuota;
                QuotaFulfilled = quotaFulfilled;
                TimesFulfilledQuota = timesFulfilledQuota;
            }

            internal int ProfitQuota { get; }

            internal int QuotaFulfilled { get; }

            internal int TimesFulfilledQuota { get; }
        }

        /// <summary>
        /// Records the before-half of the payload into this call's <c>__state</c>, so a
        /// <c>SetNewProfitQuota</c> call nested inside this one cannot overwrite it.
        ///
        /// <para><see cref="Priority.First"/> so it reads the values the game's own rollover
        /// check was made against, ahead of every Y4NGZ prefix that rewrites them.</para>
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(TimeOfDay __instance, out RolloverBefore __state)
        {
            __state = __instance != null
                ? new RolloverBefore(__instance.profitQuota, __instance.quotaFulfilled, __instance.timesFulfilledQuota)
                : default;
        }

        /// <summary>
        /// Publishes the finalized rollover.
        ///
        /// <para><b>Why the priority is below <see cref="Priority.Last"/>.</b> Harmony sorts
        /// postfixes by descending priority and only falls back to registration order between
        /// equal ones. The Y4NGZ postfixes on this method are Ship Systems' fuel refill
        /// (<see cref="Priority.First"/>), Monitor Takeover's deadline window
        /// (<see cref="Priority.HigherThanNormal"/>) and Contracted's quota rewrite
        /// (<see cref="Priority.Last"/>, <c>QuotaOverhaulSetNewProfitQuotaPatch.Postfix</c>), and
        /// this publisher after them. Declaring <c>Priority.Last</c> here too would leave which of
        /// this and the rewrite runs first up to module init order, and on the losing order
        /// <see cref="QuotaRolloverFinalized.ProfitQuotaAfter"/> would carry vanilla's value
        /// rather than the one the crew actually sees. An explicit rank below Last is the only
        /// thing that makes "last of all of them" a property of the code rather than of the
        /// bootstrap sequence — see <see cref="PublishPriority"/> for why it is written as a
        /// bare integer and not as arithmetic on <see cref="Priority.Last"/>.</para>
        ///
        /// <para><b>Where it publishes.</b> On the server, and on a process whose
        /// <c>NetworkManager</c> is absent or not listening; a listening client returns before it
        /// consumes anything. The single-publish latch refuses a count at or below the last one
        /// published (for example a reload of the same save that rolls over to that count
        /// again). A call that did not advance <c>timesFulfilledQuota</c> past the count its own
        /// prefix recorded publishes nothing, also when another call ran inside it.</para>
        ///
        /// <para><c>__state</c> is an <c>in</c> parameter: the postfix only reads it, and the
        /// Harmony003 analyzer reports every member read of a by-value struct patch parameter as
        /// a write.</para>
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPriority(PublishPriority)]
        private static void Postfix(TimeOfDay __instance, in RolloverBefore __state)
        {
            if (__instance == null)
                return;

            NetworkManager network = NetworkManager.Singleton;
            if (network != null && network.IsListening && !network.IsServer)
                return;

            if (!QuotaRolloverCheck.QuotaAdvanced(__state.TimesFulfilledQuota, __instance.timesFulfilledQuota))
                return;

            // Consumed, not peeked: a delta belongs to the rollover it was staged for, and a
            // second rollover with no payout of its own must publish a zero rather than inherit
            // this one's.
            QuotaRolloverOutcomeStaging.Consume(out int outcomeDelta, out bool countedTowardQuota);

            var payload = new QuotaRolloverFinalized(
                completedQuotaCount: __instance.timesFulfilledQuota,
                profitQuotaBefore: __state.ProfitQuota,
                quotaFulfilledBefore: __state.QuotaFulfilled,
                profitQuotaAfter: __instance.profitQuota,
                daysUntilDeadlineAfter: __instance.daysUntilDeadline,
                objectiveOutcomeDelta: outcomeDelta,
                outcomeCountedTowardQuota: countedTowardQuota);

            if (QuotaRolloverNotifications.PublishQuotaRolloverFinalized(payload))
            {
                ModuleLog.Takeover.LogInfo(
                    $"[QuotaRollover] Quota rollover {payload.CompletedQuotaCount} published " +
                    $"(quota {payload.ProfitQuotaBefore} -> {payload.ProfitQuotaAfter}, " +
                    $"objective delta {payload.ObjectiveOutcomeDelta}, " +
                    $"counted={payload.OutcomeCountedTowardQuota}).");
                return;
            }

            // Not an error: a second call with an already published count (a duplicate caller or
            // a reload of the same save). Suppressing it here is what stops milestone evaluation
            // and the payload broadcast from running twice. A staged delta re-staged after the
            // first publish would be lost by the Consume above, so re-stage what we took.
            if (outcomeDelta != 0 || countedTowardQuota)
                QuotaRolloverOutcomeStaging.ReportObjectiveOutcome(outcomeDelta, countedTowardQuota);

            ModuleLog.Takeover.LogInfo(
                "[QuotaRollover] Duplicate quota rollover publish suppressed for completed " +
                $"quota {payload.CompletedQuotaCount}.");
        }
    }
}
