// TakeoverMediaNoticeHub.cs - LGUMonitorTakeover
//
// The game's one TakeoverMediaNotices: every takeover media problem on this PC is reported here
// while a takeover plays, writes its log line once per connection, and shows as one HUD tip after
// that takeover ends, when the HUD is back. A tip still pending when the ship next leaves, the
// save resets or the connection ends is dropped, never shown in a later round or lobby.

using System;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core;
using Y4NGZCore.Lifecycle;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class TakeoverMediaNoticeHub
    {
        private const int RoundEventOrder = 100;
        private static readonly TakeoverMediaNotices Notices = new TakeoverMediaNotices();
        private static bool _initialized;

        /// <summary>
        /// Once per game, from <see cref="QuotaProgressionRegistry.Initialize"/>: the tip shows
        /// when a takeover ends; the ship leaving drops it, and the connection ending or a new
        /// one starting also lets every problem but YoutubeOff report again.
        /// </summary>
        internal static void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;
            TakeoverManager.OnTakeoverEnded += ShowPendingTip;
            Subscribe(RoundEvent.ShipLeft, "TakeoverMediaNoticeHub.DropPendingTips", DropPendingTips);
            Subscribe(RoundEvent.ShipLeftAutomatically, "TakeoverMediaNoticeHub.DropPendingTips", DropPendingTips);
            Subscribe(RoundEvent.Disconnecting, "TakeoverMediaNoticeHub.ResetForNewConnection", Notices.ResetForNewConnection);
            Subscribe(RoundEvent.SessionStarted, "TakeoverMediaNoticeHub.ResetForNewConnection", Notices.ResetForNewConnection);
        }

        /// <summary>
        /// Reports why <paramref name="source"/>, a setting value, a published file name or a
        /// YouTube link, does not play on this PC in the takeover now playing. A blank source is
        /// the built-in video and reports nothing. <paramref name="reason"/> explains
        /// <see cref="TakeoverMediaProblem.CannotBeUsed"/>; <paramref name="setting"/> names the
        /// soundtrack setting in the log line.
        /// </summary>
        internal static void Report(string source, TakeoverMediaProblem problem, TakeoverMediaRole role,
            string reason = null, string setting = null)
        {
            string trimmed = (source ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return;

            bool link = YoutubeVideoResolver.TryNormalizeYoutubeUrl(trimmed, out string normalizedUrl);
            string key = link ? normalizedUrl : trimmed.ToLowerInvariant();
            string displayName = link ? LinkLabel(normalizedUrl) : trimmed;
            if (Notices.Report(key, displayName, problem, role, reason, setting, out string logLine))
                TakeoverBootstrap.Log?.LogWarning(logLine);
        }

        /// <summary>No pending tip survives the save reset, a ship departure or a takeover that never ended.</summary>
        internal static void DropPendingTips() => Notices.DropPendingTips();

        private static void Subscribe(RoundEvent moment, string label, Action callback)
        {
            if (!RoundEvents.Subscribe(moment, ModuleHarmonyIds.MonitorTakeover, RoundEventOrder, label, callback))
                TakeoverBootstrap.Log?.LogWarning($"[MonitorTakeover] Round event {moment} refused subscriber '{label}'; "
                    + "takeover media tips may show after the round or lobby they belong to.");
        }

        // A handler that throws stops the handlers after it, among them the host's rewards
        // ceremony, so nothing escapes this one. Vanilla's CanTipDisplay never refuses a warning
        // tip shown without useSave, so a tip handed to DisplayTip is on screen.
        private static void ShowPendingTip()
        {
            try
            {
                // Unity fake-null: HUDManager.Instance is null in the menu and on teardown. The
                // tip stays pending for the next takeover end.
                HUDManager hud = HUDManager.Instance;
                if (hud == null || !Notices.TryGetTip(out string header, out string body))
                    return;
                hud.DisplayTip(header, body, true);
                Notices.MarkTipShown();
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log?.LogWarning($"[MonitorTakeover] Showing the takeover media tip failed: {ex.Message}");
            }
        }

        // Host and path, plus the video id of a /watch link: names the video without the rest
        // of its query.
        private static string LinkLabel(string normalizedUrl)
        {
            if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri uri))
                return "from the configured link";

            string label = uri.IdnHost + uri.AbsolutePath;
            foreach (string field in uri.Query.TrimStart('?').Split('&'))
            {
                if (field.Length > 2 && field.StartsWith("v=", StringComparison.OrdinalIgnoreCase))
                    return label + "?v=" + field.Substring(2);
            }
            return label;
        }
    }
}
