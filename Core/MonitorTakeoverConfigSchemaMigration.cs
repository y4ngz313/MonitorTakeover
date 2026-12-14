using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Y4NGZCore.Configuration;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// Brings <c>com.y4ngz.company.monitortakeover.cfg</c> to the current schema before the first
    /// <c>Bind</c> and stamps <c>[00 - Migration] ConfigSchemaVersion</c>, so a launch on a file
    /// already at the current schema returns without writing or reloading.
    ///
    /// <para><b>Why this is a migration and not an edit.</b> BepInEx keys a
    /// <see cref="ConfigEntry{T}"/> by (section, key), so a renamed key is a brand-new definition
    /// bound to its default, and a key nothing binds stays in the file for good. This pass moves or
    /// removes those values in the file itself, keeps the replaced file as a timestamped
    /// <c>.pre-schema-v&lt;N&gt;-&lt;UTC&gt;.bak</c> backup, and reloads the config once.</para>
    ///
    /// <para><b>Schema v2</b>, for a file stamped below 2. The media and audio keys carry names a
    /// modpack author can read without the source (<c>MumbleAudioFiles</c> becomes
    /// <c>VoiceFiles</c>, <c>EnableMediaAudio</c> becomes <c>PlayVideoSound</c>, and so on), the
    /// per-monitor on/off toggle folds into the <c>MediaPerMonitor</c> list, and the retired Mask
    /// Man key is dropped.</para>
    ///
    /// <para><b>Schema v3.</b> The keys in <see cref="SchemaV3RetiredKeys"/> go with their values.
    /// A section left without a key is not written. Every other section, including a numbered one
    /// an older layout left behind, passes through unchanged.</para>
    ///
    /// <para><b>Schema v4.</b> Each plain <c>[Quota N]</c> section's <c>Enable</c> and
    /// <c>TakeoverEnabled</c> become one <c>Mode</c>, a section switched off by <c>Enable</c> has
    /// its own dialogue and media blanked, and a reward pair still at the old defaults (3 tokens,
    /// 0 credits) moves to the new ones (0 tokens, 100 credits).</para>
    /// </summary>
    internal static class MonitorTakeoverConfigSchemaMigration
    {
        internal const string DestinationFileName = "com.y4ngz.company.monitortakeover.cfg";

        internal const int CurrentSchemaVersion = 4;

        // Mirrors src/Y4NGZCompany/Core/Y4NGZCompanyConfigMigration.cs so the two generated
        // config files carry the same stamp under the same heading and read alike.
        internal const string MigrationSection = "00 - Migration";
        internal const string MigrationVersionKey = "ConfigSchemaVersion";
        private const string ConfigHeader =
            "## Y4NGZ Monitor Takeover configuration. Renamed settings are carried over and retired ones removed automatically.";

        internal const string GeneralSection = "General";
        internal const string MediaSection = "Media";
        internal const string AudioSection = "Audio";
        internal const string PresentationSection = "Presentation";
        internal const string RewardsCeremonySection = "Rewards Ceremony";
        internal const string DiagnosticsSection = "Diagnostics";

        /// <summary>
        /// The one reward paid for each completed quota from <c>QuotaRewardPass.FirstRepeatingQuota</c>
        /// on; the <c>[Quota N]</c> sections are the quotas below it.
        /// </summary>
        internal const string RepeatingQuotaSection = "Quotas 10 And Later";

        /// <summary>The retired Mask Man takeover's key; the schema v2 step drops it.</summary>
        internal const string RetiredMaskManTailBufferKey = "Mask Man Tail Buffer";

        /// <summary>
        /// Schema v2: (section, old key, new key). A value already sitting under the new name wins
        /// and the old key is dropped.
        /// </summary>
        private static readonly KeyRename[] SchemaV2KeyRenames =
        {
            new KeyRename(MediaSection, "DefaultMediaFile", "MediaForAllQuotas"),
            new KeyRename(MediaSection, "LoopMedia", "LoopVideo"),
            new KeyRename(MediaSection, "EnableMediaAudio", "PlayVideoSound"),
            new KeyRename(MediaSection, "UseMediaLengthAsDuration", "HoldForWholeVideo"),
            new KeyRename(MediaSection, "MaxConcurrentMediaPlayers", "MaxVideosAtOnce"),
            new KeyRename(AudioSection, "Mumble Volume", "VoiceVolume"),
            new KeyRename(AudioSection, "MumbleAudioFiles", "VoiceFiles"),
            new KeyRename(AudioSection, "AlarmAudioFile", "AlarmFile"),
            new KeyRename(AudioSection, "SoundtrackSource", "Soundtrack"),
        };

        /// <summary>Schema v2 renames the per-quota <c>MediaFile</c> to <c>Media</c>.</summary>
        private const string RetiredQuotaMediaFileKey = "MediaFile";
        private const string QuotaMediaKey = "Media";

        /// <summary>
        /// Schema v2 folds the v1 pair <c>RandomPerMonitorMedia</c> (bool) plus
        /// <c>PerMonitorMediaPool</c> (list) into the single <c>MediaPerMonitor</c> list, where
        /// non-empty means on. A v1 file whose toggle is off keeps the takeover it has: the
        /// pool text is not carried, because carrying it would switch the feature on.
        /// </summary>
        private const string RetiredRandomPerMonitorMediaKey = "RandomPerMonitorMedia";
        private const string RetiredPerMonitorMediaPoolKey = "PerMonitorMediaPool";
        private const string MediaPerMonitorKey = "MediaPerMonitor";

        /// <summary>
        /// Schema v4: the per-quota switches <c>Enable</c> and <c>TakeoverEnabled</c> become one
        /// <c>Mode</c>, and the reward keys whose defaults changed.
        /// </summary>
        private const string RetiredQuotaEnableKey = "Enable";
        private const string RetiredQuotaTakeoverEnabledKey = "TakeoverEnabled";
        private const string QuotaModeKey = "Mode";
        private const string QuotaGrantTokensKey = "GrantTokensPerPlayer";
        private const string QuotaGrantCreditsKey = "GrantGroupCredits";

        /// <summary>
        /// The per-player token grant every shipped <c>[Quota N]</c> section had before schema v4,
        /// which the schema v4 step converts to 100 credits.
        /// </summary>
        internal const int LegacyQuotaTokensPerPlayer = 3;

        // The Mode values the schema v4 step writes. Literals, not QuotaMode names: what an old
        // file converts to must not follow a later rename of the enum.
        private const string ModeTakeoverAndRewards = "TakeoverAndRewards";
        private const string ModeRewardsOnly = "RewardsOnly";
        private const string ModeTakeoverOnly = "TakeoverOnly";

        /// <summary>
        /// Schema v4: the presentation keys a section switched off by <c>Enable = false</c> never
        /// used. Blanked when that section becomes <c>TakeoverOnly</c>, so it keeps the built-in
        /// dialogue and the <c>MediaForAllQuotas</c> video it played before.
        /// </summary>
        private static readonly string[] SchemaV4DisabledQuotaPresentationKeys = { "Dialogue", "DialogueFile", QuotaMediaKey };

        /// <summary>Schema v3: retired (section, key) entries, removed with their values.</summary>
        private static readonly ConfigDefinition[] SchemaV3RetiredKeys =
        {
            new ConfigDefinition("Diagnostics", "Dump Monitor Hierarchy On Orbit"),
            new ConfigDefinition("00 - Split Migration", "LegacyConfigImportVersion"),
        };

        private readonly struct KeyRename
        {
            internal readonly string Section;
            internal readonly string OldKey;
            internal readonly string NewKey;

            internal KeyRename(string section, string oldKey, string newKey)
            {
                Section = section;
                OldKey = oldKey;
                NewKey = newKey;
            }
        }

        /// <summary>Plain section for a milestone quota number, e.g. 3 -> "Quota 3".</summary>
        internal static string QuotaSection(int quota) =>
            "Quota " + quota.ToString(CultureInfo.InvariantCulture);

        internal static void MigrateSafely(ConfigFile config, ManualLogSource log)
        {
            try
            {
                Migrate(config, log);
            }
            catch (Exception ex)
            {
                // The message of an IO exception commonly carries the user's absolute profile
                // path; the type is enough to diagnose and keeps machine-local detail out of logs.
                log?.LogError(
                    $"Monitor Takeover config schema migration did not finish ({ex.GetType().Name}); "
                    + "startup continues on the current config.");
                try { config?.Reload(); }
                catch (Exception reloadEx)
                {
                    log?.LogWarning(
                        "Config reload after a failed Monitor Takeover schema migration also failed: "
                        + reloadEx.GetType().Name);
                }
            }
        }

        private static void Migrate(ConfigFile config, ManualLogSource log)
        {
            string path = Path.Combine(Paths.ConfigPath, DestinationFileName);
            Dictionary<ConfigDefinition, string> values = ConfigValuesFile.Read(path);
            int schemaVersion = ConfigValuesFile.ReadSchemaVersion(values, MigrationSection, MigrationVersionKey);
            if (schemaVersion >= CurrentSchemaVersion)
                return;

            int migrated = 0;
            int removed = 0;
            int blanked = 0;
            if (schemaVersion < 2)
                ApplySchemaV2Renames(values, ref migrated, ref removed, log);

            foreach (ConfigDefinition retired in SchemaV3RetiredKeys)
            {
                if (values.Remove(retired))
                    removed++;
            }

            if (schemaVersion < 4)
                ApplySchemaV4QuotaModes(values, ref migrated, ref removed, ref blanked);

            ConfigValuesFile.StampSchemaVersion(values, MigrationSection, MigrationVersionKey, CurrentSchemaVersion);
            ConfigValuesFile.WriteAtomic(path, values, ConfigHeader, CurrentSchemaVersion);
            config?.Reload();
            log?.LogInfo(
                $"Monitor Takeover config schema v{CurrentSchemaVersion} migration: "
                + $"moved={migrated}, dropped={removed}, blanked={blanked}. Values already in the new sections were kept.");
        }

        /// <summary>
        /// Schema v2. Moves every v1 key to its new name, folds the per-monitor pair into
        /// <c>MediaPerMonitor</c>, and drops the retired Mask Man key. Idempotent: on a file that
        /// already carries only the new names it touches nothing.
        /// </summary>
        private static void ApplySchemaV2Renames(
            Dictionary<ConfigDefinition, string> values,
            ref int migrated,
            ref int removed,
            ManualLogSource log)
        {
            foreach (KeyRename rename in SchemaV2KeyRenames)
                RenameKey(values, rename.Section, rename.OldKey, rename.NewKey, ref migrated, ref removed);

            for (int quota = 1; quota <= 9; quota++)
                RenameKey(values, QuotaSection(quota), RetiredQuotaMediaFileKey, QuotaMediaKey, ref migrated, ref removed);

            var toggleDefinition = new ConfigDefinition(MediaSection, RetiredRandomPerMonitorMediaKey);
            var poolDefinition = new ConfigDefinition(MediaSection, RetiredPerMonitorMediaPoolKey);
            var perMonitorDefinition = new ConfigDefinition(MediaSection, MediaPerMonitorKey);
            bool hadToggle = values.TryGetValue(toggleDefinition, out string toggle);
            bool hadPool = values.TryGetValue(poolDefinition, out string pool);
            if (hadToggle || hadPool)
            {
                bool wasOn = hadToggle && bool.TryParse(toggle, out bool parsed) && parsed;
                if (values.ContainsKey(perMonitorDefinition))
                {
                    removed += (hadToggle ? 1 : 0) + (hadPool ? 1 : 0);
                }
                else
                {
                    values[perMonitorDefinition] = wasOn ? (pool ?? string.Empty) : string.Empty;
                    migrated++;
                    if (hadToggle && hadPool) removed++;
                    if (!wasOn && !string.IsNullOrWhiteSpace(pool))
                    {
                        log?.LogInfo(
                            $"Monitor Takeover config: {RetiredPerMonitorMediaPoolKey} was set but "
                            + $"{RetiredRandomPerMonitorMediaKey} was off, so {MediaPerMonitorKey} is left blank and "
                            + "the takeover keeps showing one shared video. Fill it in to turn per-monitor media on.");
                    }
                }
                values.Remove(toggleDefinition);
                values.Remove(poolDefinition);
            }

            if (values.Remove(new ConfigDefinition(PresentationSection, RetiredMaskManTailBufferKey)))
                removed++;
        }

        /// <summary>
        /// Schema v4. Folds each plain quota section's <c>Enable</c> and <c>TakeoverEnabled</c> pair
        /// into <c>Mode</c> (a missing or unparseable value counts as true, the old default). A
        /// section whose <c>Enable</c> was false becomes <c>TakeoverOnly</c>, and each of its
        /// <see cref="SchemaV4DisabledQuotaPresentationKeys"/> holding a value is set to empty,
        /// counted in <paramref name="blanked"/>; a section that already has a <c>Mode</c> keeps
        /// every value. Moves the old reward defaults (3 tokens, 0 credits) to the new ones (0
        /// tokens, 100 credits). Only values already in the file are touched: no section or key is
        /// created except <c>Mode</c>, and any other reward pair stays as written.
        /// </summary>
        private static void ApplySchemaV4QuotaModes(
            Dictionary<ConfigDefinition, string> values,
            ref int migrated,
            ref int removed,
            ref int blanked)
        {
            for (int quota = 1; quota <= 9; quota++)
            {
                string section = QuotaSection(quota);
                var enableDefinition = new ConfigDefinition(section, RetiredQuotaEnableKey);
                var takeoverDefinition = new ConfigDefinition(section, RetiredQuotaTakeoverEnabledKey);
                bool hadEnable = values.TryGetValue(enableDefinition, out string enableText);
                bool hadTakeover = values.TryGetValue(takeoverDefinition, out string takeoverText);
                if (hadEnable || hadTakeover)
                {
                    var modeDefinition = new ConfigDefinition(section, QuotaModeKey);
                    if (values.ContainsKey(modeDefinition))
                    {
                        removed += (hadEnable ? 1 : 0) + (hadTakeover ? 1 : 0);
                    }
                    else
                    {
                        bool enable = !hadEnable || !bool.TryParse(enableText?.Trim(), out bool enableValue) || enableValue;
                        bool takeover = !hadTakeover || !bool.TryParse(takeoverText?.Trim(), out bool takeoverValue) || takeoverValue;
                        values[modeDefinition] = !enable ? ModeTakeoverOnly
                            : takeover ? ModeTakeoverAndRewards
                            : ModeRewardsOnly;
                        migrated++;
                        if (!enable)
                        {
                            foreach (string key in SchemaV4DisabledQuotaPresentationKeys)
                            {
                                var definition = new ConfigDefinition(section, key);
                                if (values.TryGetValue(definition, out string text) && !string.IsNullOrEmpty(text))
                                {
                                    values[definition] = string.Empty;
                                    blanked++;
                                }
                            }
                        }
                    }
                    values.Remove(enableDefinition);
                    values.Remove(takeoverDefinition);
                }

                var tokensDefinition = new ConfigDefinition(section, QuotaGrantTokensKey);
                var creditsDefinition = new ConfigDefinition(section, QuotaGrantCreditsKey);
                if (values.TryGetValue(tokensDefinition, out string tokensText)
                    && values.TryGetValue(creditsDefinition, out string creditsText)
                    && IsInteger(tokensText, LegacyQuotaTokensPerPlayer)
                    && IsInteger(creditsText, 0))
                {
                    values[tokensDefinition] = "0";
                    values[creditsDefinition] = "100";
                    migrated++;
                }
            }
        }

        private static bool IsInteger(string text, int expected) =>
            int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            && parsed == expected;

        private static void RenameKey(
            Dictionary<ConfigDefinition, string> values,
            string section,
            string oldKey,
            string newKey,
            ref int migrated,
            ref int removed)
        {
            var oldDefinition = new ConfigDefinition(section, oldKey);
            if (!values.TryGetValue(oldDefinition, out string value))
                return;

            values.Remove(oldDefinition);
            var newDefinition = new ConfigDefinition(section, newKey);
            if (values.ContainsKey(newDefinition))
            {
                removed++;
                return;
            }

            values[newDefinition] = value;
            migrated++;
        }
    }
}
