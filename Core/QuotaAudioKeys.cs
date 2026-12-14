using System;
using System.Globalization;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// How a configured takeover soundtrack relates to the built-in audio bed.
    /// <c>Off</c> is the default and plays the built-in bed unchanged.
    /// </summary>
    internal enum TakeoverSoundtrackMode
    {
        Off,
        Replace,
        Mix
    }

    /// <summary>The value one takeover audio key uses for a quota, with the host check of it.</summary>
    internal readonly struct QuotaAudioChoice<T>
    {
        /// <summary>The host check of the value that is used.</summary>
        internal readonly T Check;

        /// <summary><c>[Quota 3] AlarmFile</c> when the quota's own value is used, else the plain key.</summary>
        internal readonly string Setting;

        /// <summary>
        /// The quota's own value was set but unusable; <see cref="Check"/> and <see cref="Setting"/>
        /// are the global key's.
        /// </summary>
        internal readonly bool OwnRejected;

        /// <summary>That rejected check, for its one Warning; default otherwise.</summary>
        internal readonly T OwnCheck;

        internal QuotaAudioChoice(T check, string setting, bool ownRejected, T ownCheck)
        {
            Check = check;
            Setting = setting ?? string.Empty;
            OwnRejected = ownRejected;
            OwnCheck = ownCheck;
        }
    }

    /// <summary>
    /// The <c>[Quota N]</c> AlarmFile, VoiceFiles and Soundtrack keys over the <c>[Audio]</c> ones.
    /// A quota's own value wins when the host can use it; a blank one, or one the host check
    /// rejects, uses the global value, so no value silences one quota. Free of Unity, BepInEx and
    /// Netcode, so the headless suites run the rule the host runs; "usable" is the caller's check.
    /// </summary>
    internal static class QuotaAudioKeys
    {
        internal const string AlarmKey = "AlarmFile";
        internal const string VoicesKey = "VoiceFiles";
        internal const string SoundtrackKey = "Soundtrack";

        /// <summary>
        /// The quota's own value. It counts only for a <c>[Quota N]</c> section whose Mode uses
        /// quota dialogue and media (<see cref="QuotaModeEffects.UsesQuotaDialogueAndMedia"/>);
        /// otherwise null, and the global value is used. The caller passes the completed quota's
        /// section, never one RandomizeDialogue picked.
        /// </summary>
        internal static string OwnValue(bool hasSection, QuotaMode mode, string value) =>
            hasSection && mode.UsesQuotaDialogueAndMedia() ? value : null;

        /// <summary>The host's label for a quota's own key: <c>[Quota 3] AlarmFile</c>.</summary>
        internal static string QuotaSetting(string key, int quota) =>
            "[Quota " + quota.ToString(CultureInfo.InvariantCulture) + "] " + key;

        /// <summary>
        /// A peer's label for a file the host published for <paramref name="quota"/>:
        /// <c>AlarmFile for quota 3</c>, or the plain key without a quota. A peer cannot tell
        /// whether the host used the quota's own key or the global one.
        /// </summary>
        internal static string PublishedSetting(string key, int quota) =>
            quota > 0 ? key + " for quota " + quota.ToString(CultureInfo.InvariantCulture) : key;

        /// <summary>
        /// The value <paramref name="key"/> uses for <paramref name="quota"/>.
        /// <paramref name="check"/> receives the setting label to put into its result, then the
        /// value. A blank own value uses the global value; an own value that
        /// <paramref name="usable"/> rejects uses it too, with
        /// <see cref="QuotaAudioChoice{T}.OwnRejected"/> set.
        /// </summary>
        internal static QuotaAudioChoice<T> Pick<T>(string key, int quota, string ownValue, string globalValue,
            Func<string, string, T> check, Func<T, bool> usable)
        {
            if (string.IsNullOrWhiteSpace(ownValue))
                return new QuotaAudioChoice<T>(check(key, globalValue ?? string.Empty), key, false, default);

            string setting = QuotaSetting(key, quota);
            T own = check(setting, ownValue);
            if (usable(own))
                return new QuotaAudioChoice<T>(own, setting, false, default);
            return new QuotaAudioChoice<T>(check(key, globalValue ?? string.Empty), key, true, own);
        }

        /// <summary>
        /// The soundtrack under <paramref name="mode"/>: false, with no check run, while it is
        /// Off; otherwise true and <see cref="Pick{T}"/> of <see cref="SoundtrackKey"/>.
        /// </summary>
        internal static bool PickSoundtrack<T>(TakeoverSoundtrackMode mode, int quota, string ownValue, string globalValue,
            Func<string, string, T> check, Func<T, bool> usable, out QuotaAudioChoice<T> choice)
        {
            if (mode == TakeoverSoundtrackMode.Off)
            {
                choice = default;
                return false;
            }
            choice = Pick(SoundtrackKey, quota, ownValue, globalValue, check, usable);
            return true;
        }
    }
}
