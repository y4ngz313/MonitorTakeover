// TakeoverMediaNotices.cs - LGUMonitorTakeover
//
// Which takeover media problems this connection has already reported, the one log line for each,
// and the on-screen tip for those not yet shown. Free of Unity, BepInEx and Netcode so a test
// project compiles it alone; TakeoverMediaNoticeHub owns the instance the game uses.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZCompany.Core
{
    /// <summary>Why this player does not see or hear a takeover media source.</summary>
    internal enum TakeoverMediaProblem
    {
        /// <summary>Allow YouTube takeover videos is off on this PC.</summary>
        YoutubeOff,
        /// <summary>This PC's own file is not in the takeover folder: the host's pick, or a client's own fallback.</summary>
        MissingOnThisPc,
        /// <summary>The host's file is not on this player's PC.</summary>
        MissingOnClient,
        /// <summary>This player's file is not byte-identical to the host's.</summary>
        DiffersFromHost,
        /// <summary>The host sent the name without a checksum because it has no usable copy.</summary>
        HostHasNoCopy,
        /// <summary>The YouTube video is not in this PC's video cache yet.</summary>
        YoutubeNotReady,
        /// <summary>The file is there but this PC cannot use it; the reason says why.</summary>
        CannotBeUsed,
    }

    /// <summary>What the refused source was for.</summary>
    internal enum TakeoverMediaRole
    {
        Video,
        Soundtrack,
        MonitorEntry,
    }

    internal sealed class TakeoverMediaNotices
    {
        internal const string TipHeader = "Takeover media";
        internal const string MediaFolder = "BepInEx/config/Y4NGZCompany/MonitorTakeovers";
        private const string LogPrefix = "[MonitorTakeover] ";

        private sealed class PendingTip
        {
            internal string Key;
            internal string Name;
            internal TakeoverMediaProblem Problem;
            internal TakeoverMediaRole Role;
        }

        private readonly HashSet<(string Key, TakeoverMediaProblem Problem)> _reported =
            new HashSet<(string Key, TakeoverMediaProblem Problem)>();
        private readonly List<PendingTip> _pendingTips = new List<PendingTip>();

        /// <summary>
        /// False when <paramref name="key"/> (the normalized YouTube link, or the file name
        /// lower-cased invariant) is blank or already reported with this
        /// <paramref name="problem"/> on this connection; else true with the one log line to
        /// write. A file whose problem changes reports again. Each key has one pending tip: a
        /// newer problem replaces its text, and a video report gives it the video's tail.
        /// <paramref name="reason"/> explains <see cref="TakeoverMediaProblem.CannotBeUsed"/>;
        /// <paramref name="setting"/>, when set, names the setting in the log line instead of
        /// the role.
        /// </summary>
        internal bool Report(string key, string displayName, TakeoverMediaProblem problem, TakeoverMediaRole role,
            string reason, string setting, out string logLine)
        {
            logLine = null;
            if (string.IsNullOrEmpty(key))
                return false;

            int pending = _pendingTips.FindIndex(tip => string.Equals(tip.Key, key, StringComparison.Ordinal));
            if (!_reported.Add((key, problem)))
            {
                if (role == TakeoverMediaRole.Video && pending >= 0 && _pendingTips[pending].Problem == problem)
                    _pendingTips[pending].Role = TakeoverMediaRole.Video;
                return false;
            }

            string name = string.IsNullOrEmpty(displayName) ? key : displayName;
            logLine = LogLine(name, problem, role, reason, setting);
            if (pending < 0)
            {
                _pendingTips.Add(new PendingTip { Key = key, Name = name, Problem = problem, Role = role });
                return true;
            }

            PendingTip tip = _pendingTips[pending];
            tip.Name = name;
            tip.Problem = problem;
            if (tip.Role != TakeoverMediaRole.Video)
                tip.Role = role;
            return true;
        }

        /// <summary>
        /// The tip for every pending key: the first one's text, plus how many more the log holds.
        /// False when none is pending. Leaves them pending until <see cref="MarkTipShown"/>.
        /// </summary>
        internal bool TryGetTip(out string header, out string body)
        {
            header = null;
            body = null;
            if (_pendingTips.Count == 0)
                return false;

            header = TipHeader;
            body = TipText(_pendingTips[0]);
            if (_pendingTips.Count > 1)
                body += " (+" + (_pendingTips.Count - 1).ToString(CultureInfo.InvariantCulture) + " more in the log)";
            return true;
        }

        /// <summary>The tip <see cref="TryGetTip"/> returned is on screen; nothing is pending.</summary>
        internal void MarkTipShown() => _pendingTips.Clear();

        /// <summary>No tip is shown for anything reported so far; reported problems stay reported.</summary>
        internal void DropPendingTips() => _pendingTips.Clear();

        /// <summary>
        /// A new connection: no tip is pending and every problem may report again, except
        /// <see cref="TakeoverMediaProblem.YoutubeOff"/>, which is this PC's own setting and
        /// stays reported for the game.
        /// </summary>
        internal void ResetForNewConnection()
        {
            _pendingTips.Clear();
            _reported.RemoveWhere(entry => entry.Problem != TakeoverMediaProblem.YoutubeOff);
        }

        private static string TipText(PendingTip tip)
        {
            string tail = Tail(tip.Role) + ".";
            switch (tip.Problem)
            {
                case TakeoverMediaProblem.YoutubeOff:
                    return "YouTube videos are off on this PC; " + tail;
                case TakeoverMediaProblem.MissingOnThisPc:
                    return tip.Name + " is missing on this PC; " + tail;
                case TakeoverMediaProblem.MissingOnClient:
                    return "You do not have the host's " + tip.Name + "; " + tail;
                case TakeoverMediaProblem.DiffersFromHost:
                    return "Your " + tip.Name + " differs from the host's; " + tail;
                case TakeoverMediaProblem.HostHasNoCopy:
                    return "The host has no usable copy of " + tip.Name + "; " + tail;
                case TakeoverMediaProblem.CannotBeUsed:
                    return tip.Name + " cannot be used on this PC; " + tail;
                default:
                    return "YouTube video " + tip.Name + " is not downloaded yet; " + tail;
            }
        }

        private static string LogLine(string name, TakeoverMediaProblem problem, TakeoverMediaRole role,
            string reason, string setting)
        {
            bool link = problem == TakeoverMediaProblem.YoutubeOff || problem == TakeoverMediaProblem.YoutubeNotReady;
            string label = string.IsNullOrEmpty(setting) ? "Takeover " + RoleNoun(role) : setting;
            string subject = LogPrefix + label + " " + (link ? name : "'" + name + "'");
            string tail = "; " + Tail(role) + ".";
            // A soundtrack line that already says it is not played needs no tail repeating it.
            string notPlayedTail = role == TakeoverMediaRole.Soundtrack ? "." : tail;
            switch (problem)
            {
                case TakeoverMediaProblem.YoutubeOff:
                    return subject + " is not played: Allow YouTube takeover videos is off on this PC" + notPlayedTail;
                case TakeoverMediaProblem.MissingOnThisPc:
                    return subject + " is missing from " + MediaFolder + tail;
                case TakeoverMediaProblem.MissingOnClient:
                    return subject + " from the host is not in " + MediaFolder + " on this PC" + tail;
                case TakeoverMediaProblem.DiffersFromHost:
                    return subject + " is not identical to the host's copy, so it is not played" + notPlayedTail;
                case TakeoverMediaProblem.HostHasNoCopy:
                    return subject + " has no checksum from the host (the host has no usable copy), so it is not played" + notPlayedTail;
                case TakeoverMediaProblem.CannotBeUsed:
                    return subject + " cannot be used (" + (string.IsNullOrEmpty(reason) ? "it was rejected" : reason) + ")" + tail;
                default:
                    return subject + " is not downloaded on this PC yet" + tail;
            }
        }

        private static string RoleNoun(TakeoverMediaRole role)
        {
            switch (role)
            {
                case TakeoverMediaRole.Soundtrack:
                    return "soundtrack";
                case TakeoverMediaRole.MonitorEntry:
                    return "MediaPerMonitor entry";
                default:
                    return "video";
            }
        }

        private static string Tail(TakeoverMediaRole role)
        {
            switch (role)
            {
                case TakeoverMediaRole.Soundtrack:
                    return "no soundtrack plays";
                case TakeoverMediaRole.MonitorEntry:
                    return "that monitor shows another video";
                default:
                    return "the built-in video plays";
            }
        }
    }
}
