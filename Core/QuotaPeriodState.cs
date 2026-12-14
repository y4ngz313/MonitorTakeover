using System.Globalization;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// #1741: client mirror of the host's pricing window: the days the active period's Company
    /// buying rate ramps over. Clients use only this value, never their own config. It is a
    /// pricing input only, never a deadline: the deadline itself reaches clients through vanilla's
    /// <c>SyncTimeClientRpc</c>.
    /// </summary>
    internal static class QuotaPeriodState
    {
        internal static bool HasHostDeadlineDays { get; private set; }

        /// <summary>
        /// The host's pricing window (<see cref="PricingWindowDays"/>); 0 = vanilla's own rate.
        /// Equals the window the running period was started with only when that is above 0.
        /// </summary>
        internal static int HostDeadlineDays { get; private set; }

        /// <summary>Applies the host's pricing window; true when the mirror changed (a first receipt included).</summary>
        internal static bool ApplyHostDeadlineDays(int days)
        {
            days = QuotaMilestoneGrantParser.ClampDeadlineDays(days);
            bool changed = !HasHostDeadlineDays || HostDeadlineDays != days;
            HostDeadlineDays = days;
            HasHostDeadlineDays = true;
            return changed;
        }

        internal static void Reset()
        {
            HasHostDeadlineDays = false;
            HostDeadlineDays = 0;
        }

        /// <summary>
        /// Host: the window a period's buying rate ramps over. The window the period was started
        /// with (<see cref="QuotaDeadlineWindowRecord"/>) when above 0. A period started without one,
        /// on a profile with any window, gets vanilla's deadline length, whose ramp is vanilla's own
        /// rate except that it never drops below our 0.3 floor (<see cref="QuotaDeadlineMath.BuyingRate"/>)
        /// when the running deadline is longer (left over from an earlier window, or extended by
        /// another mod); vanilla's own ramp has no floor. A profile with no window gets 0: vanilla's
        /// rate, untouched.
        /// </summary>
        internal static int PricingWindowDays(int appliedDeadlineDays, bool anyWindowConfigured, int vanillaDeadlineDays)
        {
            appliedDeadlineDays = QuotaMilestoneGrantParser.ClampDeadlineDays(appliedDeadlineDays);
            if (appliedDeadlineDays > 0)
                return appliedDeadlineDays;

            return anyWindowConfigured ? QuotaMilestoneGrantParser.ClampDeadlineDays(vanillaDeadlineDays) : 0;
        }
    }

    /// <summary>
    /// #1741: host: the deadline window a quota period was started with, i.e. the days a deadline
    /// hook wrote at its start (a rollover, a new save's quota 1, a firing), 0 when it wrote none.
    /// It, not the live config, is what the period is priced over, and it is saved beside vanilla's
    /// own deadline as <c>"period:days"</c> and trusted only for that period. The default value is
    /// no window.
    /// </summary>
    internal readonly struct QuotaDeadlineWindowRecord
    {
        internal readonly int Period;
        internal readonly int Days;

        internal QuotaDeadlineWindowRecord(int period, int days)
        {
            Period = period > 0 ? period : 0;
            Days = Period > 0 ? QuotaMilestoneGrantParser.ClampDeadlineDays(days) : 0;
        }

        /// <summary>The window <paramref name="period"/> was started with; 0 when this record is another period's.</summary>
        internal int DaysFor(int period) => period > 0 && period == Period ? Days : 0;

        /// <summary>This record when it is <paramref name="period"/>'s, else no window.</summary>
        internal QuotaDeadlineWindowRecord For(int period) => period > 0 && period == Period ? this : default;

        internal string Encode() =>
            Period.ToString(CultureInfo.InvariantCulture) + ":" + Days.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Reads <see cref="Encode"/>'s form. False, with no window, when the value is malformed: not
        /// two unsigned integers around one ':', a period below 1 or days above the 14-day cap.
        /// </summary>
        internal static bool TryDecode(string stored, out QuotaDeadlineWindowRecord record)
        {
            record = default;
            if (string.IsNullOrEmpty(stored))
                return false;

            int separator = stored.IndexOf(':');
            if (separator <= 0 || separator != stored.LastIndexOf(':'))
                return false;

            if (!int.TryParse(stored.Substring(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int period)
                || !int.TryParse(stored.Substring(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int days)
                || period < 1 || days > QuotaMilestoneGrantParser.MaxDeadlineDays)
                return false;

            record = new QuotaDeadlineWindowRecord(period, days);
            return true;
        }
    }
}
