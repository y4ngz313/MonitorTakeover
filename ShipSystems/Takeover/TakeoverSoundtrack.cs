// TakeoverSoundtrack.cs - LGUMonitorTakeover
//
// Resolves the host's published soundtrack decision into something the
// quota takeover can try to play. Modelled on TakeoverAudioOverrides: TakeoverAudioPolicy
// owns the sandboxing and the SHA-256 host/client verification, and a local file is decoded
// by TakeoverAudioOverrides' one cache; this only turns a verified, decoded clip or a cached
// link into a plan.
//
// A plan is not proof of playback. TakeoverManager confirms that the planned source
// actually started (a local clip playing, a VideoPlayer prepared with an enabled audio track)
// and drops a failed Replace back to the built-in bed.
//
// Quota takeovers only, like every other loose-file override: a takeover without a
// payload never reads a plan.

using UnityEngine;

using Y4NGZCompany.Core;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>How the resolved soundtrack is going to be produced.</summary>
    internal enum TakeoverSoundtrackKind
    {
        /// <summary>Nothing plays; the built-in bed is untouched.</summary>
        None,
        /// <summary>A decoded local mp3/wav/ogg played through a plain AudioSource.</summary>
        LocalClip,
        /// <summary>A cached YouTube mp4 whose audio track is driven by a hidden VideoPlayer.</summary>
        YoutubeCached,
        /// <summary>
        /// The soundtrack link and the takeover's media link are the same video, so the picture
        /// player's own audio track is bound to the soundtrack source instead of decoding the
        /// same file twice.
        /// </summary>
        ReuseVideoTrack
    }

    internal readonly struct TakeoverSoundtrackPlan
    {
        internal readonly TakeoverSoundtrackMode Mode;
        internal readonly TakeoverSoundtrackKind Kind;
        internal readonly string ResolvedPath;
        internal readonly float Volume;
        /// <summary>The captured clip for <see cref="TakeoverSoundtrackKind.LocalClip"/>.</summary>
        internal readonly AudioClip Clip;

        internal TakeoverSoundtrackPlan(
            TakeoverSoundtrackMode mode, TakeoverSoundtrackKind kind, string resolvedPath, float volume, AudioClip clip)
        {
            Mode = mode;
            Kind = kind;
            ResolvedPath = resolvedPath ?? string.Empty;
            Volume = volume;
            Clip = clip;
        }

        /// <summary>
        /// True while Replace was asked for AND something is going to play or is still being
        /// confirmed. The manager drops the plan to <c>default</c> the moment playback fails, so
        /// a Replace whose source does not play never keeps the bed silent — the "never a
        /// silent takeover" rule. A volume of 0 is still a playing soundtrack.
        /// </summary>
        internal bool Silences => Mode == TakeoverSoundtrackMode.Replace && Kind != TakeoverSoundtrackKind.None;

        internal bool Active => Kind != TakeoverSoundtrackKind.None;
    }

    internal static class TakeoverSoundtrack
    {
        // Why the current plan's file does not play on this peer, reported when a takeover
        // resolves that plan, so a plan no takeover plays never queues a tip. The host's refusal
        // of its own pick belongs to the Off plan it then publishes; a peer's refusal of a
        // published file belongs to that file and checksum.
        private readonly struct FileRefusal
        {
            internal readonly bool HostOwn;
            internal readonly string Source;
            internal readonly string Hash;
            internal readonly string Setting;
            internal readonly TakeoverMediaProblem Problem;
            internal readonly string Reason;

            internal FileRefusal(bool hostOwn, string source, string hash, string setting,
                TakeoverMediaProblem problem, string reason)
            {
                HostOwn = hostOwn;
                Source = source ?? string.Empty;
                Hash = hash ?? string.Empty;
                Setting = setting;
                Problem = problem;
                Reason = reason;
            }

            internal bool IsSet => Source != null && Source.Length > 0;
        }

        private static FileRefusal _refusal;

        /// <summary>A new host plan: nothing it refused so far applies.</summary>
        internal static void ForgetRefusal() => _refusal = default;

        /// <summary>
        /// The host cannot use its own soundtrack file <paramref name="check"/> and publishes no
        /// soundtrack. Reported when its takeover resolves that plan, under
        /// <paramref name="setting"/>, the key the host read it from.
        /// </summary>
        internal static void RecordHostRefusal(TakeoverAudioFileCheck check, string setting)
        {
            TakeoverMediaFiles.Accept(false, TakeoverMediaSource.OwnPick, true, null, check.Status, check.Detail, null,
                out TakeoverMediaProblem problem, out string reason);
            _refusal = new FileRefusal(true, check.Name, null, setting, problem, reason);
        }

        /// <summary>
        /// Runs when the host publishes the plan and when a client receives it. A local
        /// file is checked against the host's hash here (<see cref="TakeoverMediaFiles.Accept"/>)
        /// and starts decoding at once; a refusal is recorded for the takeover that resolves this
        /// plan to report. A link is decoded by a VideoPlayer at playback time, so all this can do
        /// for one is make sure the download has started.
        /// </summary>
        internal static void Prepare(MonoBehaviour owner, TakeoverSoundtrackPlanWire wire)
        {
            if (owner == null) return;
            if (wire.IsOff || YoutubeVideoResolver.IsYoutubeUrl(wire.Source))
            {
                if (!wire.IsOff) YoutubeVideoResolver.Prefetch(wire.Source);
                TakeoverAudioOverrides.SelectSoundtrack(owner, wire, default);
                return;
            }

            string setting = QuotaAudioKeys.PublishedSetting(QuotaAudioKeys.SoundtrackKey, QuotaProgressionRegistry.CurrentPayloadQuota);
            TakeoverAudioFileCheck local = TakeoverAudioPolicy.CheckHostFile(QuotaProgressionRegistry.MediaDirectory, setting, wire.Source);
            bool accepted = TakeoverMediaFiles.Accept(false, TakeoverMediaSource.Host, NetworkRole.IsServerFlagSet(), wire.Hash,
                local.Status, local.Detail, () => local.Hash, out TakeoverMediaProblem problem, out string reason);
            _refusal = accepted ? default : new FileRefusal(false, wire.Source, wire.Hash, setting, problem, reason);
            TakeoverAudioOverrides.SelectSoundtrack(owner, wire, accepted ? TakeoverAudioOverrideFile.From(local) : default);
        }

        /// <summary>
        /// Resolved once, at the head of TakeoverSequence and BEFORE SetupVideo, because
        /// SetupVideoForUrl needs to know whether the picture player's audio track is the
        /// soundtrack, is muted by it, or is unaffected. <paramref name="localClip"/> is the
        /// takeover's captured local soundtrack clip, null when none was ready; the capture has
        /// already said why.
        /// </summary>
        internal static TakeoverSoundtrackPlan ResolvePlan(
            TakeoverSoundtrackPlanWire wire, string configuredMediaFile, AudioClip localClip)
        {
            if (wire.IsOff)
            {
                if (_refusal.HostOwn && NetworkRole.IsServerFlagSet())
                    ReportRefusal();
                return default;
            }

            if (YoutubeVideoResolver.IsYoutubeUrl(wire.Source))
            {
                if (!YoutubeVideoResolver.IsAllowed)
                {
                    TakeoverMediaNoticeHub.Report(wire.Source, TakeoverMediaProblem.YoutubeOff, TakeoverMediaRole.Soundtrack);
                    return default;
                }

                if (YoutubeVideoResolver.TryNormalizeYoutubeUrl(wire.Source, out string soundtrackUrl)
                    && YoutubeVideoResolver.TryNormalizeYoutubeUrl(configuredMediaFile, out string mediaUrl)
                    && string.Equals(soundtrackUrl, mediaUrl, System.StringComparison.Ordinal))
                {
                    // Same video on both settings: one decoder, and the picture player's own
                    // track becomes the soundtrack rather than a second copy of it.
                    return new TakeoverSoundtrackPlan(
                        wire.Mode, TakeoverSoundtrackKind.ReuseVideoTrack, string.Empty, wire.Volume, null);
                }

                if (YoutubeVideoResolver.TryGetCachedVideo(wire.Source, out string cached))
                    return new TakeoverSoundtrackPlan(wire.Mode, TakeoverSoundtrackKind.YoutubeCached, cached, wire.Volume, null);

                YoutubeVideoResolver.Prefetch(wire.Source);
                TakeoverMediaNoticeHub.Report(wire.Source, TakeoverMediaProblem.YoutubeNotReady, TakeoverMediaRole.Soundtrack);
                return default;
            }

            if (localClip != null)
                return new TakeoverSoundtrackPlan(wire.Mode, TakeoverSoundtrackKind.LocalClip, string.Empty, wire.Volume, localClip);
            if (_refusal.IsSet && !_refusal.HostOwn
                && string.Equals(_refusal.Source, wire.Source, System.StringComparison.Ordinal)
                && string.Equals(_refusal.Hash, wire.Hash, System.StringComparison.Ordinal))
                ReportRefusal();
            return default;
        }

        private static void ReportRefusal() =>
            TakeoverMediaNoticeHub.Report(_refusal.Source, _refusal.Problem, TakeoverMediaRole.Soundtrack,
                _refusal.Reason, _refusal.Setting);
    }
}
