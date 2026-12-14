using System;

namespace Y4NGZCore.Modules.Quota
{
    /// <summary>
    /// The finalized result of one quota rollover, published once per rollover by the host.
    ///
    /// Everything here is a plain number captured at a defined moment; nothing in it names a
    /// contract, a milestone or a config entry. The field pairs exist because two different
    /// consumers need two different sides of the same rollover: a report renderer needs the
    /// before/after quota values, and a milestone evaluator needs only
    /// <see cref="CompletedQuotaCount"/>.
    /// </summary>
    public readonly struct QuotaRolloverFinalized
    {
        /// <summary>
        /// Quotas fulfilled <em>after</em> the game applied the rollover — vanilla's
        /// <c>TimeOfDay.timesFulfilledQuota</c>. This is the value a milestone evaluator keys
        /// on, and the value that de-duplicates the publish (see
        /// <see cref="QuotaRolloverNotifications.PublishQuotaRolloverFinalized"/>).
        /// </summary>
        public readonly int CompletedQuotaCount;

        /// <summary>
        /// The quota target that was just met, captured <em>before</em> the game applied the
        /// rollover.
        /// </summary>
        public readonly int ProfitQuotaBefore;

        /// <summary>
        /// Value credited toward <see cref="ProfitQuotaBefore"/>, captured before rollover. This
        /// is the figure the rollover check was made against, so it already includes the
        /// contract outcome delta whenever
        /// <see cref="OutcomeCountedTowardQuota"/> is true.
        /// </summary>
        public readonly int QuotaFulfilledBefore;

        /// <summary>The new quota target the game set during the rollover.</summary>
        public readonly int ProfitQuotaAfter;

        /// <summary>Days left on the new deadline, read after the rollover.</summary>
        public readonly int DaysUntilDeadlineAfter;

        /// <summary>
        /// Net credit delta the objective-owning feature finalized for this quota before the
        /// game's rollover check ran — payout minus penalty. Zero when nothing was running, and
        /// zero on a machine that is not the host.
        /// </summary>
        public readonly int ObjectiveOutcomeDelta;

        /// <summary>
        /// The <b>payout-before-rollover-check leg</b>. True when
        /// <see cref="ObjectiveOutcomeDelta"/> was applied early enough that the game's rollover
        /// check saw it — that is, the delta is already inside
        /// <see cref="QuotaFulfilledBefore"/> and could have been what carried the crew over the
        /// line.
        ///
        /// <para>False means the delta landed after the check and is banked against the
        /// <em>next</em> quota instead. A consumer that attributes "this objective met the
        /// quota" must test this flag; without it the same delta reads as decisive in both
        /// orderings and the attribution is wrong exactly half the time.</para>
        /// </summary>
        public readonly bool OutcomeCountedTowardQuota;

        public QuotaRolloverFinalized(
            int completedQuotaCount,
            int profitQuotaBefore,
            int quotaFulfilledBefore,
            int profitQuotaAfter,
            int daysUntilDeadlineAfter,
            int objectiveOutcomeDelta,
            bool outcomeCountedTowardQuota)
        {
            CompletedQuotaCount = completedQuotaCount;
            ProfitQuotaBefore = profitQuotaBefore;
            QuotaFulfilledBefore = quotaFulfilledBefore;
            ProfitQuotaAfter = profitQuotaAfter;
            DaysUntilDeadlineAfter = daysUntilDeadlineAfter;
            ObjectiveOutcomeDelta = objectiveOutcomeDelta;
            OutcomeCountedTowardQuota = outcomeCountedTowardQuota;
        }
    }

    /// <summary>
    /// The single host-authoritative quota-rollover event, and the only ordering guarantee the
    /// feature assemblies share.
    ///
    /// <para><b>The settled order of one rollover:</b></para>
    /// <list type="number">
    /// <item><description>quota inputs are captured (before/after values that end up in
    /// <see cref="QuotaRolloverFinalized"/>);</description></item>
    /// <item><description>the objective-owning feature finalizes its outcome delta — this is the
    /// leg <see cref="QuotaRolloverFinalized.OutcomeCountedTowardQuota"/>
    /// describes;</description></item>
    /// <item><description>the game applies the rollover;</description></item>
    /// <item><description>QuotaRolloverPublisher publishes <see cref="QuotaRolloverFinalized"/>
    /// <b>once</b>;</description></item>
    /// <item><description>subscribers — milestone evaluation, reward offering, presentation —
    /// each run once, off that single event.</description></item>
    /// </list>
    ///
    /// <para>Publishing after step 3 is what makes the payload internally consistent: a
    /// subscriber reading <c>timesFulfilledQuota</c> itself would race the rollover and could
    /// evaluate the same milestone twice. Subscribers must therefore read the
    /// payload and not the live game state.</para>
    ///
    /// <para><b>Single publish:</b> the publisher latches
    /// <see cref="QuotaRolloverFinalized.CompletedQuotaCount"/>. Re-publishing the same or a
    /// lower count is refused and returns false, so a retry loop, a duplicate patch, or a second
    /// caller cannot fan the same rollover out twice. <see cref="ResetRunState"/> clears the
    /// latch when the save changes or the crew is fired.</para>
    ///
    /// <para><b>No subscribers</b> is not an error: the publish still latches and still returns
    /// true.</para>
    /// </summary>
    public static class QuotaRolloverNotifications
    {
        private static readonly object Gate = new object();
        private static int _lastPublishedQuotaCount = int.MinValue;
        private static bool _hasPublished;
        private static QuotaRolloverFinalized _lastPublished;

        /// <summary>
        /// Raised once per rollover, on the host, after the game has applied it. Each handler is
        /// isolated: a subscriber that throws is logged and the remaining subscribers still run,
        /// because a broken presentation must not cost the crew its milestone rewards.
        /// </summary>
        public static event Action<QuotaRolloverFinalized> QuotaRolloverFinalized;

        /// <summary>True once a rollover has been published in this run.</summary>
        public static bool HasPublished
        {
            get { lock (Gate) return _hasPublished; }
        }

        /// <summary>
        /// The most recently published payload. Meaningful only when
        /// <see cref="HasPublished"/> is true; a late subscriber may use it to catch up rather
        /// than re-deriving state from the game.
        /// </summary>
        public static QuotaRolloverFinalized LastPublished
        {
            get { lock (Gate) return _lastPublished; }
        }

        /// <summary>
        /// Publishes <paramref name="payload"/> to every subscriber, exactly once per
        /// <see cref="Quota.QuotaRolloverFinalized.CompletedQuotaCount"/>.
        ///
        /// <para>Returns true when this call is the one that published, and false when it was
        /// suppressed as a duplicate — the count is not greater than the last published one. The
        /// caller may use the false to skip its own follow-up work; it is not an error.</para>
        ///
        /// <para>Callers must invoke this only on the host, and only at step 4 of the order
        /// documented on this class. This class does not check either — it reads no netcode
        /// and no game state — so both are caller obligations.</para>
        /// </summary>
        public static bool PublishQuotaRolloverFinalized(QuotaRolloverFinalized payload)
        {
            lock (Gate)
            {
                if (_hasPublished && payload.CompletedQuotaCount <= _lastPublishedQuotaCount)
                    return false;

                _hasPublished = true;
                _lastPublishedQuotaCount = payload.CompletedQuotaCount;
                _lastPublished = payload;
            }

            Action<QuotaRolloverFinalized> handlers = QuotaRolloverFinalized;
            if (handlers == null)
                return true;

            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<QuotaRolloverFinalized>)handler)(payload);
                }
                catch (Exception ex)
                {
                    ModuleDiagnostics.Warn(
                        "[QuotaRollover] Subscriber failed for completed quota " +
                        $"{payload.CompletedQuotaCount}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            return true;
        }

        /// <summary>
        /// Clears the single-publish latch, so quota 1 of the next run is not suppressed by
        /// quota 9 of the last. Subscribers are left attached, because they belong to the plugin
        /// lifetime, not the run.
        ///
        /// <para><b>Who calls this.</b> The two run boundaries:
        /// <c>Y4NGZCompany.Core.QuotaProgressionRegistry.Tick</c>, when the current save name
        /// differs from <c>_activeSaveName</c>, and <c>QuotaRolloverPublisher.AfterResetShip</c>,
        /// when the crew is fired on the same save.</para>
        ///
        /// <para>The assembly that publishes also resets. Splitting them — one assembly
        /// publishing, another resetting — reintroduces exactly the ordering race the
        /// single-publish latch exists to remove.</para>
        ///
        /// <para>This class holds no save state and no tick, which is why this is a caller
        /// obligation rather than an automatic one.</para>
        /// </summary>
        public static void ResetRunState()
        {
            lock (Gate)
            {
                _hasPublished = false;
                _lastPublishedQuotaCount = int.MinValue;
                _lastPublished = default;
            }

            // A staged outcome belongs to the run that staged it. Leaving it behind would let
            // save B's first rollover publish save A's payout delta — the same class of
            // cross-save bleed the publish latch itself exists to stop, one field over.
            QuotaRolloverOutcomeStaging.ResetRunState();
        }

        /// <summary>
        /// <see cref="ResetRunState"/> plus detaching every subscriber. For off-engine
        /// regression harnesses that need a clean bus between cases; the shipped runtime never
        /// calls it.
        /// </summary>
        public static void ResetForTests()
        {
            QuotaRolloverFinalized = null;
            ResetRunState();
        }
    }
}
