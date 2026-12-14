using System;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.Core
{
    /// <summary>#1741: pure deadline-window arithmetic shared by host and client.</summary>
    internal static class QuotaDeadlineMath
    {
        /// <summary>The quota period that the rollover after <paramref name="timesFulfilledQuota"/> completions starts.</summary>
        internal static int PeriodQuotaAfterRollover(int timesFulfilledQuota) => timesFulfilledQuota + 1;

        /// <summary>
        /// The quota period a <c>SetNewProfitQuota</c> call started, or null when it did not advance
        /// the count (another mod skipped the rollover), in which case nothing of the deadline changes.
        /// </summary>
        internal static int? PeriodStartedByRollover(int timesFulfilledBefore, int timesFulfilledAfter) =>
            QuotaRolloverCheck.QuotaAdvanced(timesFulfilledBefore, timesFulfilledAfter) ? PeriodQuotaAfterRollover(timesFulfilledAfter) : (int?)null;

        /// <summary>
        /// A rate change smaller than this, or not finite, counts as none: float noise between this
        /// copy of vanilla's formula and the game's.
        /// </summary>
        internal const float OtherModRateTolerance = 0.0001f;

        /// <summary>Deadline length in seconds, or null (vanilla untouched) when the window is 0 days.</summary>
        internal static float? DeadlineSeconds(float totalTime, int days)
        {
            days = QuotaMilestoneGrantParser.ClampDeadlineDays(days);
            if (days <= 0) return null;
            return totalTime * days;
        }

        /// <summary>
        /// Company buying rate for the day: 0.3 on the first day of a window, ramping to 0.3+0.7
        /// on the last day, 1.0 on deadline day. Null when the window is 0 days (vanilla untouched).
        /// </summary>
        internal static float? BuyingRate(int days, int daysUntilDeadline)
        {
            if (days <= 0) return null;
            if (daysUntilDeadline <= 0) return 1f;
            float rate = 0.7f / days * (days - daysUntilDeadline) + 0.3f;
            return rate < 0.3f ? 0.3f : rate > 1f ? 1f : rate;
        }

        /// <summary>
        /// Vanilla's <c>SetBuyingRateForDay</c> arithmetic, in its operation order: 1.0 on deadline
        /// day, else a ramp from 0.3 over <paramref name="deadlineDaysAmount"/> days. Unclamped, as
        /// vanilla is: below 0.3, even negative, when more days are left than the deadline length.
        /// Never replace it with <see cref="BuyingRate"/>, which clamps.
        /// </summary>
        internal static float VanillaBuyingRate(int deadlineDaysAmount, int daysUntilDeadline)
        {
            if (daysUntilDeadline == 0) return 1f;
            float floor = 0.3f;
            float step = (1f - floor) / deadlineDaysAmount;
            return step * (deadlineDaysAmount - daysUntilDeadline) + floor;
        }

        /// <summary>
        /// Prices the day over <paramref name="windowDays"/>, keeping the change other mods made to
        /// vanilla's rate: <paramref name="rate"/> holds the rate after every earlier postfix and
        /// becomes <see cref="BuyingRate"/> plus (that rate minus <see cref="VanillaBuyingRate"/>),
        /// unclamped. False, with nothing changed, when another mod skipped
        /// <c>SetBuyingRateForDay</c> (the rate is already its own); false with
        /// <paramref name="pricedWindow"/> 0 when the window is 0 (vanilla's rate and every other
        /// mod's change stand). With no other mod the result is exactly <see cref="BuyingRate"/>.
        /// </summary>
        internal static bool TryPriceDay(bool vanillaPriced, int windowDays, int deadlineDaysAmount, int daysUntilDeadline, ref float rate, ref int pricedWindow)
        {
            if (!vanillaPriced)
                return false;

            float? ours = BuyingRate(windowDays, daysUntilDeadline);
            pricedWindow = ours.HasValue ? windowDays : 0;
            if (!ours.HasValue)
                return false;

            float change = rate - VanillaBuyingRate(deadlineDaysAmount, daysUntilDeadline);
            rate = float.IsNaN(change) || float.IsInfinity(change) || Math.Abs(change) < OtherModRateTolerance
                ? ours.Value
                : ours.Value + change;
            return true;
        }
    }
}
