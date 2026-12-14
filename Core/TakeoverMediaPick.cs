// TakeoverMediaPick.cs - LGUMonitorTakeover
//
// The order in which the host picks a takeover's media: the quota's own Media setting, a
// quotaN.mp4 dropped into the takeover folder, MediaForAllQuotas, a takeover.mp4 dropped into the
// same folder, then the built-in video. Then the file rules: where a media file must be and how
// large it may be, the checksum the host publishes for it, and whether a peer plays it. Free of
// Unity, BepInEx and Netcode so a test project compiles it alone; the picker reads the folder
// only through the caller's dropInExists.

using System;
using System.Globalization;
using System.IO;

namespace Y4NGZCompany.Core
{
    /// <summary>Which step of the media order chose the takeover's media.</summary>
    internal enum TakeoverMediaPickStep
    {
        QuotaSetting = 1,
        QuotaDropIn = 2,
        AllQuotasSetting = 3,
        AllQuotasDropIn = 4,
        BuiltIn = 5,
    }

    /// <summary>The picked media and the step that picked it.</summary>
    internal readonly struct TakeoverMediaPick
    {
        /// <summary>The trimmed setting value or drop-in file name; empty for the built-in video.</summary>
        internal readonly string Source;
        internal readonly TakeoverMediaPickStep Step;

        internal TakeoverMediaPick(string source, TakeoverMediaPickStep step)
        {
            Source = source ?? string.Empty;
            Step = step;
        }
    }

    internal static class TakeoverMediaPicker
    {
        internal const string AllQuotasDropInName = "takeover.mp4";

        internal static string QuotaDropInName(int quota) =>
            "quota" + quota.ToString(CultureInfo.InvariantCulture) + ".mp4";

        /// <summary>
        /// The first step that has a value. A set value wins whether or not its file exists; a
        /// drop-in counts only when <paramref name="dropInExists"/> says so. The quota's two steps
        /// apply only when <paramref name="quotaUsesMedia"/>: the quota has a milestone whose Mode
        /// uses dialogue and media.
        /// </summary>
        internal static TakeoverMediaPick Pick(int quota, bool quotaUsesMedia, string quotaMedia,
            string mediaForAllQuotas, Func<string, bool> dropInExists)
        {
            if (quotaUsesMedia)
            {
                string own = (quotaMedia ?? string.Empty).Trim();
                if (own.Length > 0)
                    return new TakeoverMediaPick(own, TakeoverMediaPickStep.QuotaSetting);
                string quotaDropIn = QuotaDropInName(quota);
                if (dropInExists != null && dropInExists(quotaDropIn))
                    return new TakeoverMediaPick(quotaDropIn, TakeoverMediaPickStep.QuotaDropIn);
            }

            string shared = (mediaForAllQuotas ?? string.Empty).Trim();
            if (shared.Length > 0)
                return new TakeoverMediaPick(shared, TakeoverMediaPickStep.AllQuotasSetting);
            if (dropInExists != null && dropInExists(AllQuotasDropInName))
                return new TakeoverMediaPick(AllQuotasDropInName, TakeoverMediaPickStep.AllQuotasDropIn);
            return new TakeoverMediaPick(string.Empty, TakeoverMediaPickStep.BuiltIn);
        }

        /// <summary>"&lt;step number&gt;:&lt;source&gt;", and "5:built-in" for the built-in video.</summary>
        internal static string DescribeForAudit(TakeoverMediaPick pick) =>
            ((int)pick.Step).ToString(CultureInfo.InvariantCulture) + ":"
            + (pick.Step == TakeoverMediaPickStep.BuiltIn ? "built-in" : pick.Source);
    }

    /// <summary>Where the media a peer is about to play came from.</summary>
    internal enum TakeoverMediaSource
    {
        /// <summary>The host's published payload or plan, which carries the host's checksum for a file.</summary>
        Host,
        /// <summary>
        /// This PC's own pick, which carries no host checksum: a client's fallback payload,
        /// built from its own config because no host payload for the quota arrived, or the
        /// host's own setting before it publishes.
        /// </summary>
        OwnPick,
    }

    internal static class TakeoverMediaFiles
    {
        internal static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".mp4" };
        internal const long MaxVideoBytes = 512L * 1024L * 1024L;
        internal const long MaxOtherBytes = 32L * 1024L * 1024L;

        /// <summary>
        /// The file <paramref name="name"/> names in <paramref name="root"/> under the folder
        /// sandbox, the type rule and the size limit (512 MiB for an MP4, 32 MiB for anything
        /// else). Never throws and never logs; <paramref name="detail"/> explains a refusal.
        /// </summary>
        internal static TakeoverAudioFileStatus Locate(string root, string name, string[] extensions,
            out string path, out string detail)
        {
            TakeoverAudioFileStatus status = TakeoverAudioPolicy.TryLocate(root, name, extensions,
                out path, out long length, out detail);
            if (status != TakeoverAudioFileStatus.Accepted)
                return status;
            long maxBytes = Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                ? MaxVideoBytes
                : MaxOtherBytes;
            if (length <= maxBytes)
                return TakeoverAudioFileStatus.Accepted;
            path = null;
            detail = (length / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture) + " MiB; the limit is "
                + (maxBytes / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture) + " MiB";
            return TakeoverAudioFileStatus.TooLarge;
        }

        /// <summary>
        /// The checksum the host publishes for its takeover media: <paramref name="storedChecksum"/>
        /// when it is set; otherwise, for a file, the checksum of the file of that name in
        /// <paramref name="root"/> now, so a file the host fixed after the quota was completed goes
        /// out with its checksum. A link, a blank value and a file still not usable keep an empty
        /// checksum, which every peer refuses.
        /// </summary>
        internal static string ChecksumToPublish(string root, string media, bool isLink, string storedChecksum)
        {
            string stored = (storedChecksum ?? string.Empty).Trim();
            if (stored.Length > 0 || isLink || string.IsNullOrWhiteSpace(media))
                return stored;
            return Locate(root, media, Extensions, out string path, out _) == TakeoverAudioFileStatus.Accepted
                ? TakeoverAudioPolicy.ComputeSha256(path, out _)
                : string.Empty;
        }

        /// <summary>
        /// Whether this peer plays a takeover media source, from the same inputs on the host and
        /// on every client. A link is never refused here: each peer trusts its own download of
        /// it. This PC's own pick is accepted by name under the folder, type and size rules. A
        /// host file plays only when this PC's copy hashes to <paramref name="expectedHash"/>; an
        /// empty one means the host had no usable copy, so nobody plays a file of that name
        /// unchecked. <paramref name="localHash"/> runs only when the hashes must be compared.
        /// False with the problem, and for <see cref="TakeoverMediaProblem.CannotBeUsed"/> its
        /// reason.
        /// </summary>
        internal static bool Accept(bool isLink, TakeoverMediaSource source, bool server, string expectedHash,
            TakeoverAudioFileStatus localStatus, string localDetail, Func<string> localHash,
            out TakeoverMediaProblem problem, out string reason)
        {
            problem = default;
            reason = null;
            if (isLink)
                return true;

            if (source == TakeoverMediaSource.OwnPick)
                return localStatus == TakeoverAudioFileStatus.Accepted
                    || Refuse(localStatus, localDetail, missing: TakeoverMediaProblem.MissingOnThisPc, out problem, out reason);

            TakeoverMediaProblem missing = server ? TakeoverMediaProblem.MissingOnThisPc : TakeoverMediaProblem.MissingOnClient;
            string expected = (expectedHash ?? string.Empty).Trim();
            if (expected.Length == 0)
            {
                // The host's own problem with its file says more on the host than "no copy".
                if (!server || localStatus == TakeoverAudioFileStatus.Accepted)
                {
                    problem = TakeoverMediaProblem.HostHasNoCopy;
                    return false;
                }
                return Refuse(localStatus, localDetail, missing, out problem, out reason);
            }

            if (localStatus != TakeoverAudioFileStatus.Accepted)
                return Refuse(localStatus, localDetail, missing, out problem, out reason);

            string hash = localHash?.Invoke() ?? string.Empty;
            if (hash.Length == 0)
                return Refuse(TakeoverAudioFileStatus.Unreadable, null, missing, out problem, out reason);
            if (string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                return true;

            if (server)
            {
                problem = TakeoverMediaProblem.CannotBeUsed;
                reason = "it changed since the quota was completed";
            }
            else
            {
                problem = TakeoverMediaProblem.DiffersFromHost;
            }
            return false;
        }

        private static bool Refuse(TakeoverAudioFileStatus status, string detail, TakeoverMediaProblem missing,
            out TakeoverMediaProblem problem, out string reason)
        {
            if (status == TakeoverAudioFileStatus.Missing)
            {
                problem = missing;
                reason = null;
                return false;
            }

            problem = TakeoverMediaProblem.CannotBeUsed;
            string more = string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")";
            switch (status)
            {
                case TakeoverAudioFileStatus.TooLarge:
                    reason = "it is too large" + more;
                    break;
                case TakeoverAudioFileStatus.Unsupported:
                    reason = "its file type is not supported";
                    break;
                case TakeoverAudioFileStatus.Unreadable:
                    reason = "it could not be read" + more;
                    break;
                case TakeoverAudioFileStatus.InvalidPath:
                    reason = "its name is not a valid file name" + more;
                    break;
                case TakeoverAudioFileStatus.OutsideFolder:
                    reason = "it points outside " + TakeoverMediaNotices.MediaFolder;
                    break;
                case TakeoverAudioFileStatus.NameTooLong:
                    reason = "its name is too long to send to other players";
                    break;
                default:
                    reason = "it was rejected";
                    break;
            }
            return false;
        }
    }
}
