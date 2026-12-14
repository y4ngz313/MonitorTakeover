using System.IO;
using System.Text;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// The host's takeover selection for one completed quota, as every peer reads it.
    /// Unity-free so the off-engine harnesses can compile it, and it carries the host's
    /// per-quota decisions: whether the takeover plays, the pricing window of the period that
    /// this rollover starts, and the name the reward screen shows. Clients never read their own
    /// config for any of them.
    /// </summary>
    internal readonly struct QuotaTakeoverPayload
    {
        internal readonly int Quota;
        internal readonly string Dialogue;
        internal readonly string MediaFile;
        internal readonly string MediaHash;
        internal readonly int SelectionId;
        // Loose-file audio overrides for the quota takeover only. Both list
        // fields are comma-joined and index-aligned; an entry is only present
        // when the host resolved and hashed the file itself.
        internal readonly string AlarmAudioFile;
        internal readonly string AlarmAudioHash;
        internal readonly string MumbleAudioFiles;
        internal readonly string MumbleAudioHashes;
        // The host's decision from [Quota N] Mode: whether the takeover plays for this quota. True
        // when the host has no section for it or quota progression is off.
        internal readonly bool TakeoverEnabled;
        // The host's pricing window for the period this rollover starts (the days its buying
        // rate ramps over; QuotaPeriodState.PricingWindowDays), 0 = vanilla's rate. A pricing input
        // only, never a deadline: that reaches clients through vanilla's SyncTimeClientRpc.
        internal readonly int NextDeadlineDays;
        // The host's [Quota N] Name, trimmed and cut to its wire cap, for the reward screen's
        // header; empty shows QUOTA N.
        // A client's local fallback payload carries it empty.
        internal readonly string QuotaName;

        internal QuotaTakeoverPayload(
            int quota,
            string dialogue,
            string mediaFile,
            string mediaHash,
            int selectionId,
            string alarmAudioFile,
            string alarmAudioHash,
            string mumbleAudioFiles,
            string mumbleAudioHashes,
            bool takeoverEnabled,
            int nextDeadlineDays,
            string quotaName)
        {
            Quota = quota;
            Dialogue = dialogue ?? string.Empty;
            MediaFile = mediaFile ?? string.Empty;
            MediaHash = mediaHash ?? string.Empty;
            SelectionId = selectionId;
            AlarmAudioFile = alarmAudioFile ?? string.Empty;
            AlarmAudioHash = alarmAudioHash ?? string.Empty;
            MumbleAudioFiles = mumbleAudioFiles ?? string.Empty;
            MumbleAudioHashes = mumbleAudioHashes ?? string.Empty;
            TakeoverEnabled = takeoverEnabled;
            NextDeadlineDays = nextDeadlineDays;
            QuotaName = quotaName ?? string.Empty;
        }

        internal QuotaTakeoverPayload WithDialogue(string dialogue, int selectionId) =>
            new QuotaTakeoverPayload(Quota, dialogue, MediaFile, MediaHash, selectionId,
                AlarmAudioFile, AlarmAudioHash, MumbleAudioFiles, MumbleAudioHashes,
                TakeoverEnabled, NextDeadlineDays, QuotaName);

        // A new host takeover re-reads the audio files without rerolling the dialogue, the media
        // or the selection the rollover already fixed.
        internal QuotaTakeoverPayload WithAudio(
            string alarmAudioFile, string alarmAudioHash, string mumbleAudioFiles, string mumbleAudioHashes) =>
            new QuotaTakeoverPayload(Quota, Dialogue, MediaFile, MediaHash, SelectionId,
                alarmAudioFile, alarmAudioHash, mumbleAudioFiles, mumbleAudioHashes,
                TakeoverEnabled, NextDeadlineDays, QuotaName);

        // A host re-send carries the host's current pricing window, so a DeadlineDays edit since
        // the rollover cannot send a client back to the old one.
        internal QuotaTakeoverPayload WithNextDeadlineDays(int nextDeadlineDays) =>
            new QuotaTakeoverPayload(Quota, Dialogue, MediaFile, MediaHash, SelectionId,
                AlarmAudioFile, AlarmAudioHash, MumbleAudioFiles, MumbleAudioHashes,
                TakeoverEnabled, nextDeadlineDays, QuotaName);

        // The host re-hashes the media file it carries over at a takeover start.
        internal QuotaTakeoverPayload WithMediaHash(string mediaHash) =>
            new QuotaTakeoverPayload(Quota, Dialogue, MediaFile, mediaHash, SelectionId,
                AlarmAudioFile, AlarmAudioHash, MumbleAudioFiles, MumbleAudioHashes,
                TakeoverEnabled, NextDeadlineDays, QuotaName);
    }

    /// <summary>
    /// The <c>Y4NGZCompany.QuotaTakeoverPayload.v3</c> wire format: one length-checked blob
    /// behind a leading format byte, so a new layout is a new format value rather than a reader
    /// that overruns a shorter buffer. Format 2 ends with the quota name; a blob with any other
    /// format byte is refused whole and the peer keeps its last good payload. The per-field byte
    /// caps are the UTF-8 capacities of FixedString fields, so a value that fits one is never cut.
    /// </summary>
    internal static class QuotaTakeoverPayloadWire
    {
        internal const string MessageName = "Y4NGZCompany.QuotaTakeoverPayload.v3";
        internal const byte FormatVersion = 2;

        // FixedString4096Bytes / FixedString512Bytes / FixedString128Bytes UTF-8 capacities.
        internal const int DialogueMaxBytes = 4093;
        internal const int MediaFileMaxBytes = 509;
        internal const int MediaHashMaxBytes = 125;
        internal const int AlarmAudioFileMaxBytes = 509;
        internal const int AlarmAudioHashMaxBytes = 125;
        internal const int MumbleAudioFilesMaxBytes = 4093;
        internal const int MumbleAudioHashesMaxBytes = 4093;
        internal const int QuotaNameMaxBytes = 125;

        // Encoding replaces a lone surrogate with U+FFFD, as reading a config or text file would;
        // decoding is strict, because a well-formed encoder never produces invalid UTF-8.
        private static readonly UTF8Encoding Utf8Encode = new UTF8Encoding(false, false);
        private static readonly UTF8Encoding Utf8Decode = new UTF8Encoding(false, true);

        internal static byte[] Encode(in QuotaTakeoverPayload payload)
        {
            using (var stream = new MemoryStream(256))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FormatVersion);
                writer.Write(payload.Quota);
                writer.Write(payload.SelectionId);
                writer.Write(payload.TakeoverEnabled);
                writer.Write(payload.NextDeadlineDays);
                WriteField(writer, payload.Dialogue, DialogueMaxBytes);
                WriteField(writer, payload.MediaFile, MediaFileMaxBytes);
                WriteField(writer, payload.MediaHash, MediaHashMaxBytes);
                WriteField(writer, payload.AlarmAudioFile, AlarmAudioFileMaxBytes);
                WriteField(writer, payload.AlarmAudioHash, AlarmAudioHashMaxBytes);
                WriteField(writer, payload.MumbleAudioFiles, MumbleAudioFilesMaxBytes);
                WriteField(writer, payload.MumbleAudioHashes, MumbleAudioHashesMaxBytes);
                WriteField(writer, payload.QuotaName, QuotaNameMaxBytes);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// False for an unknown format byte, a truncated or over-long blob, a field longer than
        /// its cap, or bytes that are not UTF-8. The caller keeps whatever payload it had.
        /// </summary>
        internal static bool TryDecode(byte[] blob, out QuotaTakeoverPayload payload)
        {
            payload = default;
            if (blob == null || blob.Length == 0) return false;
            try
            {
                using (var stream = new MemoryStream(blob, false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadByte() != FormatVersion) return false;
                    int quota = reader.ReadInt32();
                    int selectionId = reader.ReadInt32();
                    bool takeoverEnabled = reader.ReadBoolean();
                    int nextDeadlineDays = reader.ReadInt32();
                    if (!TryReadField(reader, DialogueMaxBytes, out string dialogue)
                        || !TryReadField(reader, MediaFileMaxBytes, out string mediaFile)
                        || !TryReadField(reader, MediaHashMaxBytes, out string mediaHash)
                        || !TryReadField(reader, AlarmAudioFileMaxBytes, out string alarmAudioFile)
                        || !TryReadField(reader, AlarmAudioHashMaxBytes, out string alarmAudioHash)
                        || !TryReadField(reader, MumbleAudioFilesMaxBytes, out string mumbleAudioFiles)
                        || !TryReadField(reader, MumbleAudioHashesMaxBytes, out string mumbleAudioHashes)
                        || !TryReadField(reader, QuotaNameMaxBytes, out string quotaName))
                        return false;
                    if (stream.Position != stream.Length) return false;
                    payload = new QuotaTakeoverPayload(quota, dialogue, mediaFile, mediaHash, selectionId,
                        alarmAudioFile, alarmAudioHash, mumbleAudioFiles, mumbleAudioHashes,
                        takeoverEnabled, nextDeadlineDays, quotaName);
                    return true;
                }
            }
            catch (EndOfStreamException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }

        private static void WriteField(BinaryWriter writer, string value, int maxBytes)
        {
            byte[] bytes = TruncateUtf8(value, maxBytes);
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }

        private static bool TryReadField(BinaryReader reader, int maxBytes, out string value)
        {
            value = string.Empty;
            int length = reader.ReadUInt16();
            if (length > maxBytes) return false;
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) return false;
            value = Utf8Decode.GetString(bytes);
            return true;
        }

        /// <summary>
        /// The longest prefix of <paramref name="value"/> whose UTF-8 form fits in
        /// <paramref name="maxBytes"/>, never splitting a surrogate pair.
        /// </summary>
        internal static byte[] TruncateUtf8(string value, int maxBytes)
        {
            value = value ?? string.Empty;
            if (Utf8Encode.GetByteCount(value) <= maxBytes) return Utf8Encode.GetBytes(value);

            int bytes = 0;
            int chars = 0;
            while (chars < value.Length)
            {
                bool pair = char.IsHighSurrogate(value[chars]) && chars + 1 < value.Length && char.IsLowSurrogate(value[chars + 1]);
                int width = pair ? 4 : Utf8Width(value[chars]);
                if (bytes + width > maxBytes) break;
                bytes += width;
                chars += pair ? 2 : 1;
            }
            return Utf8Encode.GetBytes(value.Substring(0, chars));
        }

        /// <summary>
        /// <paramref name="value"/> as a peer decodes it from a field capped at
        /// <paramref name="maxBytes"/>: cut and encoded exactly as <see cref="Encode"/> writes it.
        /// </summary>
        internal static string AsSent(string value, int maxBytes) => Utf8Decode.GetString(TruncateUtf8(value, maxBytes));

        // A lone surrogate encodes as the 3-byte U+FFFD replacement.
        private static int Utf8Width(char c) => c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
    }
}
