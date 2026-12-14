using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// The host's quota facts for the Employee File, in <see cref="QuotaStatusSnapshot.Publish"/>'s order. Unity-free
    /// so the off-engine harnesses run the rules the game runs.
    /// </summary>
    internal readonly struct QuotaStatusFacts
    {
        internal readonly int Quota;
        internal readonly string QuotaName;
        internal readonly bool ShowsNext;
        internal readonly int UnlockCount;
        internal readonly string Unlocks;
        internal readonly int GrantCount;
        internal readonly string Grants;

        internal QuotaStatusFacts(
            int quota, string quotaName, bool showsNext, int unlockCount, string unlocks, int grantCount, string grants)
        {
            Quota = quota;
            QuotaName = quotaName ?? string.Empty;
            ShowsNext = showsNext;
            UnlockCount = unlockCount;
            Unlocks = unlocks ?? string.Empty;
            GrantCount = grantCount;
            Grants = grants ?? string.Empty;
        }

        /// <summary>The quota the crew is working toward: one past the completed ones, never below 1.</summary>
        internal static int NextQuota(int completedQuotas) => Math.Max(0, Math.Min(completedQuotas, int.MaxValue - 1)) + 1;

        /// <summary>
        /// The host's facts for the quota after <paramref name="completedQuotas"/>. False, with nothing to publish,
        /// without a game state or on a challenge-moon save. The name is the section's, trimmed and cut as the
        /// takeover payload cuts it, blank without a section. <see cref="ShowsNext"/> needs quota progression on and
        /// either a section whose Mode is not Nothing or, without a section, at least one line; then the counts are
        /// the non-blank lines of each group (at most <see cref="QuotaStatusWire.MaxCount"/>) and the texts those
        /// lines joined by <c>", "</c>, cut to <see cref="QuotaStatusWire.MaxListBytes"/> by whole characters.
        /// Otherwise the counts are 0 and the texts blank. Every string is as a client decodes it, so the host's
        /// own copy matches theirs.
        /// </summary>
        internal static bool TryMake(
            bool hasGameState, bool isChallengeFile, int completedQuotas, bool progressionEnabled,
            bool hasSection, QuotaMode mode, string sectionName,
            IReadOnlyList<string> unlockTexts, IReadOnlyList<string> grantTexts,
            out QuotaStatusFacts facts)
        {
            facts = default;
            if (!hasGameState || isChallengeFile)
                return false;

            int quota = NextQuota(completedQuotas);
            string name = hasSection
                ? QuotaTakeoverPayloadWire.AsSent((sectionName ?? string.Empty).Trim(), QuotaTakeoverPayloadWire.QuotaNameMaxBytes)
                : string.Empty;
            int unlockCount = CountLines(unlockTexts);
            int grantCount = CountLines(grantTexts);
            bool showsNext = progressionEnabled && (hasSection ? mode != QuotaMode.Nothing : unlockCount + grantCount > 0);
            facts = showsNext
                ? new QuotaStatusFacts(quota, name, true,
                    Math.Min(unlockCount, QuotaStatusWire.MaxCount), JoinLines(unlockTexts),
                    Math.Min(grantCount, QuotaStatusWire.MaxCount), JoinLines(grantTexts))
                : new QuotaStatusFacts(quota, name, false, 0, string.Empty, 0, string.Empty);
            return true;
        }

        // A blank line would leave a count with no text, which every client refuses.
        private static int CountLines(IReadOnlyList<string> lines)
        {
            int count = 0;
            if (lines != null)
            {
                foreach (string line in lines)
                {
                    if (!string.IsNullOrEmpty(line))
                        count++;
                }
            }
            return count;
        }

        private static string JoinLines(IReadOnlyList<string> lines)
        {
            if (lines == null)
                return string.Empty;
            var joined = new StringBuilder();
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line))
                    continue;
                if (joined.Length > 0)
                    joined.Append(", ");
                joined.Append(line);
            }
            return QuotaTakeoverPayloadWire.AsSent(joined.ToString(), QuotaStatusWire.MaxListBytes);
        }
    }

    /// <summary>
    /// The <c>Y4NGZCompany.QuotaStatus.v1</c> message, host to every client: a format byte, the quota, the
    /// shows-next byte, the two counts, then the name and the two lists as a ushort length and UTF-8. A peer that never
    /// registered the handler drops it. A blob that breaks any rule of <see cref="TryDecode"/> is refused whole and the
    /// peer keeps the facts it had.
    /// </summary>
    internal static class QuotaStatusWire
    {
        internal const string MessageName = "Y4NGZCompany.QuotaStatus.v1";
        internal const byte Format = 1;
        internal const int MaxListBytes = 400;
        internal const int MaxCount = 999;

        // Format, quota, shows-next, two counts, then three ushort-prefixed strings at their caps: 945 bytes, so the
        // blob and its int length stay under this repo's 1024-byte ceiling for an unfragmented message (NGO's own
        // limit is about 1300 bytes with its headers).
        internal const int MaxEncodedBytes =
            sizeof(byte) + sizeof(int) + sizeof(byte) + sizeof(int) + sizeof(int)
            + sizeof(ushort) + QuotaTakeoverPayloadWire.QuotaNameMaxBytes
            + 2 * (sizeof(ushort) + MaxListBytes);

        private static readonly UTF8Encoding Utf8Decode = new UTF8Encoding(false, true);

        internal static byte[] Encode(in QuotaStatusFacts facts)
        {
            using (var stream = new MemoryStream(MaxEncodedBytes))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Format);
                writer.Write(facts.Quota);
                writer.Write(facts.ShowsNext ? (byte)1 : (byte)0);
                writer.Write(facts.UnlockCount);
                writer.Write(facts.GrantCount);
                WriteField(writer, facts.QuotaName, QuotaTakeoverPayloadWire.QuotaNameMaxBytes);
                WriteField(writer, facts.Unlocks, MaxListBytes);
                WriteField(writer, facts.Grants, MaxListBytes);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// False for a length outside <see cref="AcceptsLength"/>, another format byte, a truncated blob or one with
        /// bytes left over, a string over its cap or not UTF-8, a quota below 1, a count below 0 or over
        /// <see cref="MaxCount"/>, a count with a blank text or a text with a zero count, any count or text while
        /// shows-next is off, and a shows-next byte other than 0 or 1.
        /// </summary>
        internal static bool TryDecode(byte[] blob, out QuotaStatusFacts facts)
        {
            facts = default;
            if (blob == null || !AcceptsLength(blob.Length))
                return false;
            try
            {
                using (var stream = new MemoryStream(blob, false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadByte() != Format)
                        return false;
                    int quota = reader.ReadInt32();
                    byte showsNext = reader.ReadByte();
                    int unlockCount = reader.ReadInt32();
                    int grantCount = reader.ReadInt32();
                    if (!TryReadField(reader, QuotaTakeoverPayloadWire.QuotaNameMaxBytes, out string quotaName)
                        || !TryReadField(reader, MaxListBytes, out string unlocks)
                        || !TryReadField(reader, MaxListBytes, out string grants)
                        || stream.Position != stream.Length)
                        return false;
                    if (quota < 1 || showsNext > 1
                        || !ValidGroup(showsNext == 1, unlockCount, unlocks)
                        || !ValidGroup(showsNext == 1, grantCount, grants))
                        return false;
                    facts = new QuotaStatusFacts(quota, quotaName, showsNext == 1, unlockCount, unlocks, grantCount, grants);
                    return true;
                }
            }
            catch (EndOfStreamException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }

        /// <summary>A blob length worth reading: 1 to <see cref="MaxEncodedBytes"/>, checked before any allocation.</summary>
        internal static bool AcceptsLength(int length) => length >= 1 && length <= MaxEncodedBytes;

        /// <summary>
        /// Only a client reads the message, and only from the server: the host's own send to everyone can reach its
        /// own handler.
        /// </summary>
        internal static bool ShouldRead(bool localIsServer, ulong sender, ulong serverClientId) =>
            !localIsServer && sender == serverClientId;

        /// <summary>Publishes a valid blob into <see cref="QuotaStatusSnapshot"/>; a bad one changes nothing.</summary>
        internal static bool TryApply(byte[] blob)
        {
            if (!TryDecode(blob, out QuotaStatusFacts facts))
                return false;
            QuotaStatusSnapshot.Publish(
                facts.Quota, facts.QuotaName, facts.ShowsNext, facts.UnlockCount, facts.Unlocks, facts.GrantCount, facts.Grants);
            return true;
        }

        // Shows-next off carries no count and no text; on, a count always has its text and a text its count.
        private static bool ValidGroup(bool showsNext, int count, string text)
        {
            if (count < 0 || count > MaxCount)
                return false;
            if (!showsNext)
                return count == 0 && text.Length == 0;
            return (count > 0) == (text.Length > 0);
        }

        private static void WriteField(BinaryWriter writer, string value, int maxBytes)
        {
            byte[] bytes = QuotaTakeoverPayloadWire.TruncateUtf8(value, maxBytes);
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }

        private static bool TryReadField(BinaryReader reader, int maxBytes, out string value)
        {
            value = string.Empty;
            int length = reader.ReadUInt16();
            if (length > maxBytes)
                return false;
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
                return false;
            value = Utf8Decode.GetString(bytes);
            return true;
        }
    }
}
