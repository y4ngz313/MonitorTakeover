using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// One quota's reward screen as the host cut it: the UNLOCKED and GRANTED groups, each with
    /// the lines it shows in screen order and how many it left out. The host sends exactly this,
    /// so every player draws the same rows.
    /// </summary>
    internal sealed class QuotaRewardScreen
    {
        /// <summary>Rows the screen holds when both groups show; a row is a line or a group's <c>+K MORE</c>.</summary>
        internal const int SlotsWithBothGroups = 7;

        /// <summary>Rows the screen holds when one group shows.</summary>
        internal const int SlotsWithOneGroup = 8;

        /// <summary>The longest line in UTF-8 bytes. The host cuts a longer line and shows the cut line itself.</summary>
        internal const int LineMaxBytes = 125;

        // A cut screen keeps at least this many GRANTED rows, or one more than its pinned lines.
        private const int GrantedRowsWhenCut = 3;

        internal QuotaRewardScreen(string[] unlocked, int unlockedHidden, string[] granted, int grantedHidden)
        {
            Unlocked = unlocked ?? Array.Empty<string>();
            UnlockedHidden = unlockedHidden;
            Granted = granted ?? Array.Empty<string>();
            GrantedHidden = grantedHidden;
        }

        internal IReadOnlyList<string> Unlocked { get; }
        internal int UnlockedHidden { get; }
        internal IReadOnlyList<string> Granted { get; }
        internal int GrantedHidden { get; }

        internal bool IsEmpty => Unlocked.Count == 0 && Granted.Count == 0;

        /// <summary>The rows the UNLOCKED group takes: its lines and, when it left some out, its <c>+K MORE</c>.</summary>
        internal int UnlockedRows => Rows(Unlocked.Count, UnlockedHidden);

        internal int GrantedRows => Rows(Granted.Count, GrantedHidden);

        internal static int Rows(int lines, int hidden) => lines + (hidden > 0 ? 1 : 0);

        internal static int Slots(bool bothGroups) => bothGroups ? SlotsWithBothGroups : SlotsWithOneGroup;

        internal static string MoreText(int hidden) => "+" + hidden + " MORE";

        /// <summary>
        /// True for the GRANTED group (free upgrades, next-landing items, tokens, credits, fuel);
        /// false for UNLOCKED (forced route, contracts, ship upgrade unlocks, constellations,
        /// moons, suits, store items).
        /// </summary>
        internal static bool IsGranted(QuotaRewardLineKind kind)
        {
            switch (kind)
            {
                case QuotaRewardLineKind.FreeUpgrade:
                case QuotaRewardLineKind.NextLandingItem:
                case QuotaRewardLineKind.Tokens:
                case QuotaRewardLineKind.Credits:
                case QuotaRewardLineKind.Fuel:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A pinned line is never left out: the forced route and the three payouts.</summary>
        internal static bool IsPinned(QuotaRewardLineKind kind) =>
            kind == QuotaRewardLineKind.ForcedRoute
            || kind == QuotaRewardLineKind.Tokens
            || kind == QuotaRewardLineKind.Credits
            || kind == QuotaRewardLineKind.Fuel;

        /// <summary>
        /// Groups the host's lines and fits them to the screen's rows. When they do not fit, GRANTED
        /// keeps three rows (or one more than its pinned lines), UNLOCKED takes what is left, and
        /// GRANTED takes back any row UNLOCKED does not need. A cut group shows its pinned lines,
        /// then its first other lines in screen order, and ends with <c>+K MORE</c>.
        /// </summary>
        internal static QuotaRewardScreen Fit(IReadOnlyList<QuotaRewardScreenLine> lines)
        {
            var unlocked = new List<QuotaRewardScreenLine>();
            var granted = new List<QuotaRewardScreenLine>();
            if (lines != null)
            {
                foreach (QuotaRewardScreenLine line in lines)
                    (IsGranted(line.Kind) ? granted : unlocked).Add(line);
            }

            int slots = Slots(unlocked.Count > 0 && granted.Count > 0);
            int unlockedSlots = unlocked.Count;
            int grantedSlots = granted.Count;
            if (unlocked.Count + granted.Count > slots)
            {
                grantedSlots = Math.Min(granted.Count, Math.Max(GrantedRowsWhenCut, CountPinned(granted) + 1));
                unlockedSlots = Math.Min(unlocked.Count, slots - grantedSlots);
                grantedSlots = Math.Min(granted.Count, slots - unlockedSlots);
            }

            string[] unlockedShown = Cut(unlocked, unlockedSlots, out int unlockedHidden);
            string[] grantedShown = Cut(granted, grantedSlots, out int grantedHidden);
            return new QuotaRewardScreen(unlockedShown, unlockedHidden, grantedShown, grantedHidden);
        }

        private static string[] Cut(List<QuotaRewardScreenLine> group, int slots, out int hidden)
        {
            int others = group.Count <= slots ? group.Count : Math.Max(0, slots - 1 - CountPinned(group));
            var shown = new List<string>(Math.Min(group.Count, slots));
            foreach (QuotaRewardScreenLine line in group)
            {
                if (!IsPinned(line.Kind))
                {
                    if (others == 0) continue;
                    others--;
                }
                shown.Add(QuotaTakeoverPayloadWire.AsSent(line.Text, LineMaxBytes));
            }
            hidden = Math.Min(group.Count - shown.Count, ushort.MaxValue);
            return shown.ToArray();
        }

        private static int CountPinned(List<QuotaRewardScreenLine> group)
        {
            int pinned = 0;
            foreach (QuotaRewardScreenLine line in group)
            {
                if (IsPinned(line.Kind))
                    pinned++;
            }
            return pinned;
        }
    }

    /// <summary>
    /// Layout A's vertical placement, in pixels from the top of the 768x432 screen: the groups
    /// start under the header's rule, each with a heading above its rows.
    /// </summary>
    internal static class QuotaRewardScreenLayout
    {
        internal const float BodyTop = 100f;

        // A size-20 heading line (1.09 em) and 6 px under it.
        internal const float HeadingHeight = 27.8f;

        internal const float GroupGap = 8f;

        // A size-34 line, 1.09 em.
        internal const float RowStep = 37.06f;

        // Ascent and descent of a size-34 line: where a row's glyphs end below its top.
        internal const float RowGlyphHeight = 34f;

        /// <summary>The lowest a row's glyphs may reach, 8 px above the screen's bottom edge.</summary>
        internal const float BodyBottomLimit = 424f;

        /// <summary>Top of the GRANTED heading: under UNLOCKED's rows and the gap, or at the body top.</summary>
        internal static float GrantedHeadingTop(int unlockedRows) =>
            unlockedRows > 0 ? BodyTop + HeadingHeight + unlockedRows * RowStep + GroupGap : BodyTop;

        /// <summary>Top of row <paramref name="row"/> under a heading whose top is <paramref name="headingTop"/>.</summary>
        internal static float RowTop(float headingTop, int row) => headingTop + HeadingHeight + row * RowStep;

        /// <summary>Where the last row's glyphs end; the body top when neither group has rows.</summary>
        internal static float BodyBottom(int unlockedRows, int grantedRows)
        {
            if (grantedRows > 0) return RowTop(GrantedHeadingTop(unlockedRows), grantedRows - 1) + RowGlyphHeight;
            if (unlockedRows > 0) return RowTop(BodyTop, unlockedRows - 1) + RowGlyphHeight;
            return BodyTop;
        }
    }

    /// <summary>
    /// The screen blob of <c>Y4NGZCompany.QuotaUnlockAnnouncement.v2</c>, which the message
    /// carries after its quota. A format byte, then UNLOCKED and GRANTED, each as a line count,
    /// each line as a UTF-8 field of at most <see cref="QuotaRewardScreen.LineMaxBytes"/> bytes,
    /// and the count of lines it left out.
    /// </summary>
    internal static class QuotaRewardScreenWire
    {
        internal const string MessageName = "Y4NGZCompany.QuotaUnlockAnnouncement.v2";
        internal const byte FormatVersion = 1;

        /// <summary>The largest blob a valid screen encodes to: eight full lines in one group.</summary>
        internal const int MaxBlobBytes =
            1 + 2 * (1 + 2) + QuotaRewardScreen.SlotsWithOneGroup * (2 + QuotaRewardScreen.LineMaxBytes);

        private static readonly UTF8Encoding Utf8Decode = new UTF8Encoding(false, true);

        internal static byte[] Encode(QuotaRewardScreen screen)
        {
            using (var stream = new MemoryStream(256))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FormatVersion);
                WriteGroup(writer, screen.Unlocked, screen.UnlockedHidden);
                WriteGroup(writer, screen.Granted, screen.GrantedHidden);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// False for an unknown format byte, a truncated or over-long blob, a line over its cap,
        /// bytes that are not UTF-8, a hidden count with no lines, or more rows than the screen
        /// holds for that mix of groups.
        /// </summary>
        internal static bool TryDecode(byte[] blob, out QuotaRewardScreen screen)
        {
            screen = null;
            if (blob == null || blob.Length == 0 || blob.Length > MaxBlobBytes) return false;
            try
            {
                using (var stream = new MemoryStream(blob, false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadByte() != FormatVersion) return false;
                    if (!TryReadGroup(reader, out string[] unlocked, out int unlockedHidden)
                        || !TryReadGroup(reader, out string[] granted, out int grantedHidden)
                        || stream.Position != stream.Length)
                        return false;

                    int unlockedRows = QuotaRewardScreen.Rows(unlocked.Length, unlockedHidden);
                    int grantedRows = QuotaRewardScreen.Rows(granted.Length, grantedHidden);
                    if (unlockedRows + grantedRows > QuotaRewardScreen.Slots(unlocked.Length > 0 && granted.Length > 0))
                        return false;

                    screen = new QuotaRewardScreen(unlocked, unlockedHidden, granted, grantedHidden);
                    return true;
                }
            }
            catch (EndOfStreamException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }

        private static void WriteGroup(BinaryWriter writer, IReadOnlyList<string> lines, int hidden)
        {
            writer.Write((byte)lines.Count);
            foreach (string line in lines)
            {
                byte[] bytes = QuotaTakeoverPayloadWire.TruncateUtf8(line, QuotaRewardScreen.LineMaxBytes);
                writer.Write((ushort)bytes.Length);
                writer.Write(bytes);
            }
            writer.Write((ushort)Math.Min(hidden, ushort.MaxValue));
        }

        private static bool TryReadGroup(BinaryReader reader, out string[] lines, out int hidden)
        {
            hidden = 0;
            lines = null;
            int count = reader.ReadByte();
            if (count > QuotaRewardScreen.SlotsWithOneGroup) return false;
            lines = new string[count];
            for (int i = 0; i < lines.Length; i++)
            {
                int length = reader.ReadUInt16();
                if (length > QuotaRewardScreen.LineMaxBytes) return false;
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length) return false;
                lines[i] = Utf8Decode.GetString(bytes);
            }
            hidden = reader.ReadUInt16();
            return hidden == 0 || lines.Length > 0;
        }
    }
}
