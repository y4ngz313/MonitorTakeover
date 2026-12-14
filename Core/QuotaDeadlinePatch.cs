using System;
using HarmonyLib;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// #1741: per-quota deadline windows (<c>[Quota N] DeadlineDays</c>) and the buying-rate ramp
    /// that follows them.
    ///
    /// <para><b>Authority.</b> The deadline is written on the host only, from the host's live
    /// config, and reaches clients through vanilla's own <c>SyncTimeClientRpc</c>, which is sent
    /// explicitly because vanilla only pushes the deadline while <c>globalTime</c> advances, and
    /// it does not advance in orbit. A client's buying rate uses only the host-replicated pricing
    /// window (<see cref="QuotaPeriodState"/>), never its own config; with no host window it keeps
    /// vanilla's rate.</para>
    ///
    /// <para><b>Pricing window.</b> The days the rate ramps over
    /// (<see cref="QuotaPeriodState.PricingWindowDays"/>): the window the running period was
    /// started with when above 0; on a profile with any window, vanilla's deadline length, which
    /// is vanilla's own ramp except that a deadline longer than vanilla's (left over from an
    /// earlier window, or extended by another mod) never drives it below our 0.3 floor
    /// (<see cref="QuotaDeadlineMath.BuyingRate"/>; vanilla's ramp has no floor and goes below 0.3,
    /// even negative, when more days are left than its deadline length); 0 (vanilla's rate,
    /// untouched) on a profile with no window. The host decides it and replicates it, so a client
    /// never needs the host's other sections.</para>
    ///
    /// <para><b>Applied window.</b> The host records the days each period start wrote (a
    /// rollover, a new save's quota 1, a firing; 0 when it wrote none) as a
    /// <see cref="QuotaDeadlineWindowRecord"/>, saves it whenever vanilla saves its own deadline
    /// and restores it on load for the same period only. So the pricing follows the deadline the
    /// crew actually got, across a reload too: a live edit of the running period's
    /// <c>DeadlineDays</c> applies at the next period start, as the deadline itself does.</para>
    ///
    /// <para><b>One rate on every peer.</b> Each peer prices the day itself, as vanilla does, so
    /// every price is the same function of host-owned inputs: the pricing window and
    /// <c>floor(timeUntilDeadline / totalTime)</c>. Vanilla prices at day change; when either
    /// input changes outside that, every peer re-prices through <see cref="RepriceInOrbit"/>:
    /// on entering orbit, on a deadline sync, and when the window changes (the host when it
    /// broadcasts it, a client when it receives it). The window is <em>known</em> on the host
    /// always, and on a client once the host's window arrived this session, 0 included; a known 0
    /// puts back vanilla's own rate where an earlier window's rate is still in force (a client
    /// that priced its firing with the old period's window). Only in orbit: vanilla fixes the rate
    /// for a whole landed day, and its periodic landed-day deadline sync must not move it.</para>
    ///
    /// <para><b>Ordering.</b> The <c>SetNewProfitQuota</c> postfix here writes the window at
    /// <see cref="Priority.HigherThanNormal"/>; a later postfix of another mod can still change
    /// the deadline, and the rollover publisher (priority -10) runs after both and reports the
    /// deadline that stands. A call another mod skipped without advancing
    /// <c>timesFulfilledQuota</c> changes nothing here. The buying-rate postfix runs at -10, after
    /// every other mod's postfix, and adds the change another mod made to vanilla's rate to ours;
    /// when another mod skipped <c>SetBuyingRateForDay</c> it writes nothing.</para>
    /// </summary>
    [HarmonyPatch]
    internal static class QuotaDeadlinePatch
    {
        /// <summary>The quota period a new save, or a fired crew, starts in.</summary>
        private const int FirstQuotaPeriod = 1;

        /// <summary>
        /// The buying-rate postfix's Harmony priority: after every other mod's postfix at
        /// <see cref="Priority.Last"/> or above, so it sees their change. A bare integer because -1
        /// is HarmonyX's unset value (see <c>QuotaRolloverPublisher.PublishPriority</c>).
        /// </summary>
        private const int PricingPriority = -10;

        private static bool _resyncAfterFiredSequence;

        // Host: the window the running period was started with. Set at every period start and on
        // load (TakeoverRoutePolicy), saved beside vanilla's deadline by AfterSaveGameValues.
        private static QuotaDeadlineWindowRecord _appliedWindow;

        // Window days that produced this peer's current rate; 0 = vanilla's own rate. Lets a known
        // 0 restore vanilla's rate without re-running SetBuyingRateForDay where vanilla's already
        // stands, so a profile with no DeadlineDays set prices exactly as vanilla does.
        private static int _lastPricedWindow;

        /// <summary>The fulfilled-quota count the <c>SetNewProfitQuota</c> call starts from.</summary>
        [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SetNewProfitQuota))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void BeforeSetNewProfitQuota(TimeOfDay __instance, out int __state)
        {
            __state = __instance != null ? __instance.timesFulfilledQuota : 0;
        }

        /// <summary>
        /// Quota N &gt; 1: the rollover that starts quota N applies <c>[Quota N] DeadlineDays</c>.
        /// Runs after vanilla's local <c>SyncNewProfitQuotaClientRpc</c> reset the deadline to 3
        /// days, so the window written here is the one that is synced out. A call that did not
        /// advance <c>timesFulfilledQuota</c> (another mod skipped the rollover) changes nothing.
        /// </summary>
        [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SetNewProfitQuota))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.HigherThanNormal)]
        private static void AfterSetNewProfitQuota(TimeOfDay __instance, int __state)
        {
            try
            {
                if (__instance == null || !__instance.IsServer)
                    return;

                int? started = QuotaDeadlineMath.PeriodStartedByRollover(__state, __instance.timesFulfilledQuota);
                if (!started.HasValue)
                    return;

                int period = started.Value;
                int days = QuotaProgressionRegistry.HostDeadlineDaysForPeriod(period);
                bool applied = TryApplyDeadline(__instance, days);
                _appliedWindow = new QuotaDeadlineWindowRecord(period, applied ? days : 0);
                if (!applied)
                    return;

                __instance.SyncTimeClientRpc(__instance.globalTime, (int)__instance.timeUntilDeadline);
                ModuleLog.Takeover.LogInfo($"[QuotaDeadline] Quota {period} deadline set to {days} days.");
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSetNewProfitQuota: {ex}");
            }
        }

        /// <summary>
        /// Records whether the host is loading a save that has never stored a deadline, i.e. a
        /// new save, before vanilla gives it the default one.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), "SetTimeAndPlanetToSavedSettings")]
        [HarmonyPrefix]
        private static void BeforeSetTimeAndPlanetToSavedSettings(StartOfRound __instance, out bool __state)
        {
            __state = false;
            try
            {
                GameNetworkManager manager = GameNetworkManager.Instance;
                if (__instance == null || !__instance.IsServer || manager == null)
                    return;

                __state = !ES3.KeyExists("DeadlineTime", manager.currentSaveFileName);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.BeforeSetTimeAndPlanetToSavedSettings: {ex}");
            }
        }

        /// <summary>
        /// Every load: restores the forced route and the running period's window from the save.
        /// Quota 1 on a new save: replaces the default deadline vanilla just loaded. No client is
        /// connected yet; a joiner receives the deadline in vanilla's connect RPC.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), "SetTimeAndPlanetToSavedSettings")]
        [HarmonyPostfix]
        private static void AfterSetTimeAndPlanetToSavedSettings(StartOfRound __instance, bool __state)
        {
            try
            {
                if (__instance == null || !__instance.IsServer)
                    return;

                TakeoverRoutePolicy.OnHostSaveLoaded();

                TimeOfDay timeOfDay = TimeOfDay.Instance;
                if (__instance.isChallengeFile || timeOfDay == null)
                    return;

                if (__state)
                {
                    int days = QuotaProgressionRegistry.HostDeadlineDaysForPeriod(FirstQuotaPeriod);
                    bool applied = TryApplyDeadline(timeOfDay, days);
                    _appliedWindow = new QuotaDeadlineWindowRecord(FirstQuotaPeriod, applied ? days : 0);
                    if (applied)
                        ModuleLog.Takeover.LogInfo($"[QuotaDeadline] New save: quota 1 deadline set to {days} days.");
                }

                // Vanilla priced the loaded day inside this method, before the window was restored
                // or applied above. With no window, vanilla's own price again.
                timeOfDay.SetBuyingRateForDay();
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSetTimeAndPlanetToSavedSettings: {ex}");
            }
        }

        /// <summary>
        /// Fired: the run restarts at quota 1, so <c>[Quota 1] DeadlineDays</c> applies and any
        /// forced route is cleared.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ResetShip))]
        [HarmonyPostfix]
        private static void AfterResetShip(StartOfRound __instance)
        {
            try
            {
                if (__instance == null || !__instance.IsServer)
                    return;

                TakeoverRoutePolicy.ClearForcedRoute("the crew was fired");

                TimeOfDay timeOfDay = TimeOfDay.Instance;
                if (__instance.isChallengeFile || timeOfDay == null)
                    return;

                int days = QuotaProgressionRegistry.HostDeadlineDaysForPeriod(FirstQuotaPeriod);
                bool applied = TryApplyDeadline(timeOfDay, days);
                _appliedWindow = new QuotaDeadlineWindowRecord(FirstQuotaPeriod, applied ? days : 0);

                // ResetShip's own OnDayChanged priced the day against vanilla's 3-day reset and the
                // previous period's window; re-priced whether or not quota 1 has a window.
                timeOfDay.SetBuyingRateForDay();
                if (!applied)
                    return;

                timeOfDay.SyncTimeClientRpc(timeOfDay.globalTime, (int)timeOfDay.timeUntilDeadline);
                _resyncAfterFiredSequence = true;
                ModuleLog.Takeover.LogInfo($"[QuotaDeadline] Fired: quota 1 deadline set to {days} days.");
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterResetShip: {ex}");
            }
        }

        /// <summary>
        /// Every peer runs its own <c>ResetShip</c> in the fired sequence, at about the moment the
        /// host's sync above arrives, so a client can reset its deadline to vanilla's 3 days after
        /// receiving it. The host sends this RPC only once every client reported back from that
        /// sequence, so syncing again here is the one point where no client can still overwrite it.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.EndPlayersFiredSequenceClientRpc))]
        [HarmonyPostfix]
        private static void AfterEndPlayersFiredSequence(StartOfRound __instance)
        {
            try
            {
                if (!_resyncAfterFiredSequence || __instance == null || !__instance.IsServer)
                    return;

                _resyncAfterFiredSequence = false;
                TimeOfDay timeOfDay = TimeOfDay.Instance;
                if (timeOfDay != null)
                    timeOfDay.SyncTimeClientRpc(timeOfDay.globalTime, (int)timeOfDay.timeUntilDeadline);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterEndPlayersFiredSequence: {ex}");
            }
        }

        /// <summary>
        /// Host: saves the running period's window beside the deadline vanilla just saved, under
        /// the same conditions vanilla saves <c>QuotasPassed</c> and <c>DeadlineTime</c>, so the
        /// saved window always describes the saved deadline.
        /// </summary>
        [HarmonyPatch(typeof(GameNetworkManager), "SaveGameValues")]
        [HarmonyPostfix]
        private static void AfterSaveGameValues(GameNetworkManager __instance)
        {
            try
            {
                StartOfRound round = StartOfRound.Instance;
                TimeOfDay timeOfDay = TimeOfDay.Instance;
                if (__instance == null || !__instance.isHostingGame || round == null || timeOfDay == null)
                    return;

                if (round.isChallengeFile || !round.inShipPhase || round.beganLoadingNewLevel
                    || (RoundManager.Instance != null && RoundManager.Instance.dungeonIsGenerating))
                    return;

                int period = QuotaDeadlineMath.PeriodQuotaAfterRollover(timeOfDay.timesFulfilledQuota);
                TakeoverRoutePolicy.PersistDeadlineWindow(_appliedWindow.For(period));
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSaveGameValues: {ex}");
            }
        }

        /// <summary>
        /// Host, fired: vanilla just saved a fresh quota 1 with its own deadline, which no window
        /// describes. The quota 1 window applied after it is saved with vanilla's next save.
        /// </summary>
        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.ResetSavedGameValues))]
        [HarmonyPostfix]
        private static void AfterResetSavedGameValues(GameNetworkManager __instance)
        {
            try
            {
                if (__instance != null && __instance.isHostingGame)
                    TakeoverRoutePolicy.PersistDeadlineWindow(default);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterResetSavedGameValues: {ex}");
            }
        }

        /// <summary>
        /// <c>SyncTimeClientRpc</c> writes the deadline but never refreshes the deadline monitor;
        /// a client otherwise redraws it only during a landed day. Every peer, host included,
        /// re-prices in orbit, since the deadline the rate derives from may just have changed (a
        /// rollover's or a firing's new window).
        /// </summary>
        [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SyncTimeClientRpc))]
        [HarmonyPostfix]
        private static void AfterSyncTime(TimeOfDay __instance)
        {
            try
            {
                if (__instance == null || StartOfRound.Instance == null)
                    return;

                if (!__instance.IsServer)
                    __instance.UpdateProfitQuotaCurrentTime();
                RepriceInOrbit(__instance);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSyncTime: {ex}");
            }
        }

        /// <summary>
        /// Every peer, on reaching orbit (after a day, a rollover or a firing): the inputs settled
        /// while the ship was away, and vanilla's rollover wrote a flat 0.3 rather than pricing.
        /// </summary>
        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        [HarmonyPostfix]
        private static void AfterSetShipReadyToLand()
        {
            try
            {
                RepriceInOrbit(TimeOfDay.Instance);
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSetShipReadyToLand: {ex}");
            }
        }

        /// <summary>
        /// Every peer: replaces vanilla's ramp with one over the active pricing window and adds the
        /// change any other mod's postfix made to vanilla's rate
        /// (<see cref="QuotaDeadlineMath.TryPriceDay"/>). The host derives the window from the
        /// period <c>timesFulfilledQuota + 1</c> was started with; a client uses only the
        /// host-replicated window. A 0 window, or a client that has none yet, keeps vanilla's rate
        /// and every other mod's change. A call another mod skipped writes nothing.
        /// </summary>
        [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.SetBuyingRateForDay))]
        [HarmonyPostfix]
        [HarmonyPriority(PricingPriority)]
        private static void AfterSetBuyingRateForDay(TimeOfDay __instance, bool __runOriginal)
        {
            try
            {
                StartOfRound round = StartOfRound.Instance;
                if (__instance == null || round == null || round.isChallengeFile)
                    return;

                int days = TryGetActiveWindowDays(__instance, out int known) ? known : 0;
                int vanillaDays = __instance.quotaVariables != null ? __instance.quotaVariables.deadlineDaysAmount : 0;
                float rate = round.companyBuyingRate;
                if (QuotaDeadlineMath.TryPriceDay(__runOriginal, days, vanillaDays, __instance.daysUntilDeadline, ref rate, ref _lastPricedWindow))
                    round.companyBuyingRate = rate;
            }
            catch (Exception ex)
            {
                ModuleLog.Takeover.LogError($"QuotaDeadlinePatch.AfterSetBuyingRateForDay: {ex}");
            }
        }

        /// <summary>
        /// Re-prices the day on this peer when the ship is in orbit and the window is known. A
        /// window above 0 prices its ramp; a known 0 re-prices only when this peer's rate came from
        /// an earlier window, which puts back vanilla's own rate. Unknown (a client with nothing
        /// from the host yet): left alone. Same path as vanilla's own pricing, so
        /// <see cref="AfterSetBuyingRateForDay"/> decides the rate.
        /// </summary>
        internal static void RepriceInOrbit(TimeOfDay timeOfDay)
        {
            StartOfRound round = StartOfRound.Instance;
            if (timeOfDay == null || round == null || !round.inShipPhase || round.isChallengeFile || timeOfDay.totalTime <= 0f)
                return;

            if (!TryGetActiveWindowDays(timeOfDay, out int days))
                return;

            if (days > 0 || _lastPricedWindow > 0)
                timeOfDay.SetBuyingRateForDay();
        }

        /// <summary>
        /// The active period's pricing window. Host: always known, from the window the period was
        /// started with. Client: known only once the host's window arrived this session (0
        /// included); false before that.
        /// </summary>
        private static bool TryGetActiveWindowDays(TimeOfDay timeOfDay, out int days)
        {
            if (timeOfDay.IsServer)
            {
                days = HostPricingWindowDays(QuotaDeadlineMath.PeriodQuotaAfterRollover(timeOfDay.timesFulfilledQuota));
                return true;
            }

            days = QuotaPeriodState.HasHostDeadlineDays ? QuotaPeriodState.HostDeadlineDays : 0;
            return QuotaPeriodState.HasHostDeadlineDays;
        }

        /// <summary>
        /// Host only: the pricing window of the period the crew is in now, which is what the
        /// period-state snapshot and every takeover payload replicate. 0 before the game is up.
        /// </summary>
        internal static int HostActivePricingWindowDays()
        {
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            return timeOfDay != null
                ? HostPricingWindowDays(QuotaDeadlineMath.PeriodQuotaAfterRollover(timeOfDay.timesFulfilledQuota))
                : 0;
        }

        /// <summary>
        /// Host only: the pricing window of quota period <paramref name="periodQuota"/>: the window
        /// it was started with, else the vanilla-length floor when the live config has any window.
        /// </summary>
        internal static int HostPricingWindowDays(int periodQuota)
        {
            TimeOfDay timeOfDay = TimeOfDay.Instance;
            int vanillaDays = timeOfDay != null && timeOfDay.quotaVariables != null
                ? timeOfDay.quotaVariables.deadlineDaysAmount
                : 0;
            return QuotaPeriodState.PricingWindowDays(
                _appliedWindow.DaysFor(periodQuota), HostHasAnyDeadlineWindow(), vanillaDays);
        }

        /// <summary>Host: the window restored from the save for the period it loaded into (TakeoverRoutePolicy).</summary>
        internal static void RestoreAppliedWindow(QuotaDeadlineWindowRecord record)
        {
            _appliedWindow = record;
        }

        private static bool HostHasAnyDeadlineWindow()
        {
            // The [Quota N] sections are the quotas below the repeating reward's; only they set a window.
            for (int quota = FirstQuotaPeriod; quota < QuotaRewardPass.FirstRepeatingQuota; quota++)
            {
                if (QuotaProgressionRegistry.HostDeadlineDaysForPeriod(quota) > 0)
                    return true;
            }

            return false;
        }

        private static bool TryApplyDeadline(TimeOfDay timeOfDay, int days)
        {
            if (timeOfDay.totalTime <= 0f)
                return false;

            float? seconds = QuotaDeadlineMath.DeadlineSeconds(timeOfDay.totalTime, days);
            if (!seconds.HasValue)
                return false;

            timeOfDay.timeUntilDeadline = seconds.Value;
            timeOfDay.UpdateProfitQuotaCurrentTime();
            return true;
        }
    }
}
