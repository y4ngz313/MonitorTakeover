using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using Y4NGZCore.Modules.Quota;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    internal static partial class QuotaProgressionRegistry
    {
        // Completed quotas whose host ceremony point already fired this run; cleared with
        // the registry's new-save / new-lobby reset and when the crew is fired (ResetForNewRun),
        // so a new run can fire it again.
        private static readonly HashSet<int> _ceremonyPointsRaised = new HashSet<int>();
        internal static event Action<int> HostCeremonyPoint;

        // Whether the host reward retry is running, so only its start and stop are logged.
        private static bool _retrying;

        // The saves whose completed count past QuotaRewardPass.MaxRepeatingQuota was reported,
        // so that Warning shows once per save per game session, not on every pass.
        private static readonly HashSet<string> RepeatingCapWarnedSaves = new HashSet<string>(StringComparer.Ordinal);

        private static readonly Action<string> Info = message => _log?.LogInfo(message);

        /// <summary>
        /// Host, the crew was fired (QuotaRolloverPublisher's ResetShip hook): a new run starts at
        /// quota 1 on the same save, and it pays and shows every quota again. The payload recorded
        /// for the last run's quota no longer holds a decision for anything, every quota owes its
        /// ceremony point again, the reward ledger starts empty, and no retry or token replay of
        /// the fired run is left pending. Runs whether quota progression is on or off.
        /// </summary>
        internal static void ResetForNewRun()
        {
            _hasCurrentPayload = false;
            _ceremonyPointsRaised.Clear();
            _tokenReplayAttemptsRemaining = 0;
            _retrying = false;
            SaveLedger(QuotaRewardLedger.NewRunLedger(),
                "the save still holds the fired run's reward ledger, so after a reload the new run's quotas read as already paid.");
        }

        // Logs only when the host retry starts (an owed, payable reward appeared) or stops.
        private static void LogRetryTransition(string owedRewardId)
        {
            bool retrying = owedRewardId != null;
            if (retrying == _retrying) return;
            _retrying = retrying;
            _log?.LogInfo(retrying
                ? $"[QuotaProgression] Quota reward {owedRewardId} is owed and can be paid; retrying every 5 s until it lands."
                : "[QuotaProgression] No owed quota reward can be paid now; the reward retry stops.");
        }

        /// <summary>Host only; raised at most once per completed quota per run (see <see cref="ResetForNewRun"/>).</summary>
        internal static void RaiseHostCeremonyPoint(int completedQuota)
        {
            // Every caller is already host-side; this keeps a stray client call, and a profile
            // with quota progression switched off, from applying any milestone effect.
            NetworkManager network = NetworkManager.Singleton;
            if (_enabled?.Value != true || network == null || !network.IsServer) return;
            if (!_ceremonyPointsRaised.Add(completedQuota)) return;
            Action<int> handlers = HostCeremonyPoint;
            if (handlers == null) return;
            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try { ((Action<int>)handler)(completedQuota); }
                catch (Exception ex) { _log?.LogWarning($"Quota ceremony point handler failed for quota {completedQuota}: {ex}"); }
            }
        }

        /// <summary>
        /// Whether completing <paramref name="completedQuota"/> plays the monitor takeover:
        /// the decision recorded in the payload this peer holds for that quota. Host use: it reads
        /// back the payload it built and sent, whose bit <see cref="DecideHostTakeover"/> took once
        /// from its config at the rollover (or a debug completion, or at orbit when none was
        /// recorded), so a config edit before orbit cannot split it from its clients. True without
        /// a payload for that quota: a rollover leg that arms before the payload is built arms
        /// provisionally, and the decision then moves the gate. A client never decides from this:
        /// it arms provisionally and starts only on the host's decision received after the arm
        /// (<see cref="QuotaPresentationGate"/>).
        /// </summary>
        internal static bool ShouldPlayTakeover(int completedQuota) =>
            !_hasCurrentPayload || _currentPayload.Quota != completedQuota || _currentPayload.TakeoverEnabled;

        /// <summary>Host: the ship owned <paramref name="upgrade"/> when <paramref name="quota"/>'s reward pass offered it. False on a client, which has no ledger.</summary>
        internal static bool IsRewardUpgradeOwned(int quota, string upgrade) =>
            NetworkManager.Singleton?.IsServer == true && QuotaRewardLedger.WasOwned(LoadLedger(), quota, upgrade);

        // The Mode a quota without a [Quota N] section has, here and on its reward screen
        // (RepeatingSummary).
        private const QuotaMode NoSectionMode = QuotaMode.TakeoverAndRewards;

        // The host's one read of [Quota N] Mode per completed quota, made only where that
        // quota's payload is built and sent (PublishHostDecision). True (the takeover plays) when
        // quota progression is off or the quota has no section. A rollover leg that armed before
        // this decision is moved to match.
        private static bool DecideHostTakeover(int quota)
        {
            bool hasSection = Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone) && milestone != null;
            QuotaMode mode = hasSection ? milestone.Mode.Value : NoSectionMode;
            bool takeover = QuotaModeEffects.HostPlaysTakeover(_enabled?.Value == true, hasSection, mode);
            if (QuotaPresentationGate.OnHostDecision(quota, takeover))
            {
                _log?.LogInfo(takeover
                    ? $"[QuotaProgression] Quota {quota} plays its takeover; it is queued for orbit."
                    : $"[QuotaProgression] Quota {quota} has Mode = {mode}, which has no takeover; its ceremony, if any, runs at orbit.");
            }
            return takeover;
        }

        /// <summary>
        /// Milestone evaluation for one rollover. Host-only, once per rollover.
        ///
        /// <para>Reads <see cref="QuotaRolloverFinalized.CompletedQuotaCount"/> from the payload
        /// rather than <c>TimeOfDay.timesFulfilledQuota</c>: the publisher captured it after the
        /// game applied the rollover, and a subscriber re-reading live state could evaluate the
        /// same milestone twice.</para>
        ///
        /// <para>The takeover payload and its decision go out whether or not quota
        /// progression is on, because a client starts a takeover only on the host's decision;
        /// with progression off that decision is always true. Only the milestone work below
        /// depends on progression.</para>
        /// </summary>
        private static void OnQuotaRolloverFinalized(QuotaRolloverFinalized rollover)
        {
            if (NetworkManager.Singleton?.IsServer != true) return;

            int quota = Math.Max(0, rollover.CompletedQuotaCount);
            PublishHostDecision(quota);
            if (_enabled?.Value != true) return;
            ApplyRewardsThroughQuota(quota);
            QuotaProgressionSuitGate.OnUnlockStateMaybeChanged(quota);
            // With the presentation off no takeover and no ceremony will run, so nothing
            // later reaches the ceremony point; this rollover is it.
            if (!Y4NGZCompany.Bootstrap.TakeoverBootstrap.PresentationActive)
                RaiseHostCeremonyPoint(quota);
        }

        private static void OnRewardProviderAvailable(string rewardKind)
        {
            if (_enabled?.Value != true || NetworkManager.Singleton?.IsServer != true) return;
            int completedQuota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            if (completedQuota < 1) return;
            ApplyRewardsThroughQuota(completedQuota);
        }

        /// <summary>
        /// Debug entry point that forces milestone evaluation for the current quota.
        ///
        /// <para>The <em>real</em> path is <see cref="OnQuotaRolloverFinalized"/>, driven by the
        /// single host-authoritative rollover event. This is only for the debug controller,
        /// which asks for a milestone to be replayed without a rollover having happened; it
        /// reads live game state precisely because there is no payload to read. Like the
        /// rollover, it publishes the takeover decision whether or not progression is on.</para>
        /// </summary>
        internal static void OnQuotaCompleted()
        {
            if (NetworkManager.Singleton?.IsServer != true) return;
            int quota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            PublishHostDecision(quota);
            if (_enabled?.Value != true) return;
            ApplyRewardsThroughQuota(quota);
            QuotaProgressionSuitGate.OnUnlockStateMaybeChanged(quota);
        }

        // Host. The one place a completed quota's takeover decision is made, recorded and
        // published: the rollover, the debug completion, and the orbit step or a payload build
        // that finds no payload holding a decision for its quota (EnsureHostDecision).
        private static void PublishHostDecision(int quota)
        {
            _currentPayload = BuildPayload(quota, reportAudio: true, DecideHostTakeover(quota));
            _hasCurrentPayload = true;
            SendPayload(_currentPayload);
            PrepareTakeoverAudio(_currentPayload);
            SendSoundtrack(BuildSoundtrackPlan());
            SendMediaPlan(BuildMediaPlan(_currentPayload));
        }

        /// <summary>
        /// Host, before it starts or skips the takeover of <paramref name="quota"/>: the
        /// payload must hold its decision for that quota. The rollover normally recorded it. When
        /// none did (that publish was refused, or the flag was armed without one), the host
        /// decides now, records and sends it, and the presentation gate moves to match.
        /// </summary>
        internal static void EnsureHostDecision(int quota)
        {
            if (NetworkManager.Singleton?.IsServer != true) return;
            if (_hasCurrentPayload && _currentPayload.Quota == quota) return;
            _log?.LogInfo($"[QuotaProgression] No recorded takeover decision for quota {quota}; deciding it now.");
            PublishHostDecision(quota);
        }

        private static void ApplyRewardsThroughQuota(int completedQuota)
        {
            HashSet<string> ledger = LoadLedger();
            // The retry pass runs every few seconds while anything is owed, and its steady
            // state changes nothing, so the ledger is only written when it actually moved.
            if (QuotaRewardPass.Apply(ledger, CurrentRewardSpecs(), completedQuota, Info))
                SaveLedger(ledger);
        }

        // The host's snapshot tick calls this while quota progression is on, so a rollover, a
        // reload, switching progression on and a save change are all seen within one tick. The
        // Warning shows once per save per game session; past the cap a save already warned
        // returns before any spec is built.
        private static void WarnPastRepeatingCap(int completedQuota)
        {
            if (completedQuota <= QuotaRewardPass.MaxRepeatingQuota) return;
            string save = CurrentSaveName();
            if (RepeatingCapWarnedSaves.Contains(save)
                || _repeatingReward == null || _repeatingReward.Spec(completedQuota).PaysNothing)
                return;
            RepeatingCapWarnedSaves.Add(save);
            _log?.LogWarning(
                $"[QuotaProgression] {completedQuota} quotas are completed, but [{MonitorTakeoverConfigSchemaMigration.RepeatingQuotaSection}] pays up to quota "
                + $"{QuotaRewardPass.MaxRepeatingQuota} only: quotas {QuotaRewardPass.MaxRepeatingQuota + 1} to {completedQuota} get no repeating reward.");
        }

        private static int GetRandomizedIndex(int count, int quota, string salt)
        {
            if (count <= 1) return 0;
            if (_randomizeWithoutReplacement?.Value != true)
                return Math.Abs(StableHash(CurrentSaveName() + ":" + salt + ":" + quota)) % count;

            var order = Enumerable.Range(0, count).ToArray();
            var random = new System.Random(Math.Abs(StableHash(CurrentSaveName() + ":" + salt)));
            for (int i = order.Length - 1; i > 0; i--)
            {
                int swap = random.Next(0, i + 1);
                int value = order[i];
                order[i] = order[swap];
                order[swap] = value;
            }
            return order[Math.Max(0, quota - 1) % count];
        }
    }
}
