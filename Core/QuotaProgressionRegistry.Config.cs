using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Net;
using Y4NGZCore.Modules.Quota;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    internal sealed class QuotaMilestoneConfig
    {
        internal readonly int Quota;
        internal readonly ConfigEntry<QuotaMode> Mode;
        internal readonly ConfigEntry<string> Name;
        internal readonly ConfigEntry<string> Dialogue;
        internal readonly ConfigEntry<string> DialogueFile;
        internal readonly ConfigEntry<string> MediaFile;
        internal readonly ConfigEntry<string> UnlockContracts;
        internal readonly ConfigEntry<string> UnlockShipUpgradePurchases;
        internal readonly ConfigEntry<string> UnlockConstellations;
        internal readonly ConfigEntry<string> UnlockMoons;
        internal readonly ConfigEntry<string> UnlockSuits;
        internal readonly ConfigEntry<string> UnlockStoreItems;
        internal readonly QuotaRewardOptions Rewards;
        internal readonly QuotaMilestoneOptions Options;

        internal QuotaMilestoneConfig(ConfigFile config, int quota, ManualLogSource log)
        {
            Quota = quota;
            // Plain "Quota N". MonitorTakeoverConfigSchemaMigration owns the name so the
            // migration's per-quota key renames cannot drift from the section these entries
            // bind in.
            string section = MonitorTakeoverConfigSchemaMigration.QuotaSection(quota);
            Mode = QuotaMilestoneOptions.BindMode(config, section, log);
            Name = QuotaMilestoneOptions.BindName(config, section);
            Dialogue = config.Bind(section, "Dialogue", string.Empty, "Inline takeover dialogue. Use \\n for line breaks; blank uses built-in dialogue.");
            DialogueFile = config.Bind(section, "DialogueFile", string.Empty, "Optional UTF-8 .txt file under BepInEx/config/Y4NGZCompany/MonitorTakeovers.");
            // The key is "Media" in the file; the field is MediaFile.
            MediaFile = config.Bind(section, "Media", string.Empty, "Video (MP4), image (PNG or JPG), or full YouTube link shown on the ship monitors when this quota is completed. A blank value first plays " + TakeoverMediaPicker.QuotaDropInName(quota) + " from BepInEx/config/Y4NGZCompany/MonitorTakeovers when that file is there, with no config edit. Blank then uses MediaForAllQuotas from the Media section, then " + TakeoverMediaPicker.AllQuotasDropInName + " from the same folder when that file is there, and if there is none, the built-in Y4NGZ video. Files go in BepInEx/config/Y4NGZCompany/MonitorTakeovers and every player needs an identical copy or they see the built-in video; a YouTube link is downloaded and cached by each player in the background.");
            UnlockContracts = config.Bind(section, "UnlockContracts", string.Empty, "Comma-separated stable contract IDs that begin rolling at this quota.");
            UnlockShipUpgradePurchases = config.Bind(section, "UnlockShipUpgradePurchases", string.Empty, "Comma-separated stable ship-upgrade IDs unlocked for purchase at this quota.");
            UnlockConstellations = config.Bind(section, "UnlockConstellations", string.Empty, "Comma-separated constellation names unlocked at this quota.");
            UnlockMoons = config.Bind(section, "UnlockMoons", string.Empty, "Comma-separated moon names as the terminal shows them (e.g. Titan, Artifice) that cannot be routed to until this quota. Moons not named in any quota stay available.");
            UnlockSuits = config.Bind(section, "UnlockSuits", string.Empty, "Comma-separated suit unlockable names (as in StartOfRound.unlockablesList, e.g. Green suit) hidden from the suit rack until this quota.");
            UnlockStoreItems = config.Bind(section, "UnlockStoreItems", string.Empty, "Comma-separated store item names (as in Terminal.buyableItemsList, e.g. Pro-flashlight) unavailable for purchase until this quota.");
            ConfigEntry<int> tokens = QuotaMilestoneOptions.BindGrantTokensPerPlayer(config, section);
            ConfigEntry<int> credits = QuotaMilestoneOptions.BindGrantGroupCredits(config, section);
            ConfigEntry<float> fuel = QuotaMilestoneOptions.BindGrantShipFuel(config, section);
            Options = QuotaMilestoneOptions.Bind(config, section,
                message => QuotaProgressionRegistry.LogMilestoneWarning("[" + section + "] " + message));
            Rewards = new QuotaRewardOptions(tokens, credits, fuel, Options.Grants);
        }

        internal IEnumerable<string> Contracts => Split(UnlockContracts.Value);
        internal IEnumerable<string> Upgrades => Split(UnlockShipUpgradePurchases.Value);
        internal IEnumerable<string> Constellations => Split(UnlockConstellations.Value);
        internal IEnumerable<string> Moons => Split(UnlockMoons.Value);
        internal IEnumerable<string> Suits => Split(UnlockSuits.Value);
        internal IEnumerable<string> StoreItems => Split(UnlockStoreItems.Value);

        private static IEnumerable<string> Split(string value) => (value ?? string.Empty)
            .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => item.Length > 0);
    }

    internal static partial class QuotaProgressionRegistry
    {
        private static ConfigEntry<bool> _retryPending;
        private static ConfigEntry<bool> _randomizeDialogue;
        private static ConfigEntry<bool> _randomizeWithoutReplacement;
        private static ConfigEntry<string> _defaultMediaFile;
        private static ConfigEntry<bool> _allowYoutube;
        private static ConfigEntry<string> _mumbleAudioFiles;
        private static ConfigEntry<string> _alarmAudioFile;
        private static ConfigEntry<string> _soundtrackSource;
        private static ConfigEntry<TakeoverSoundtrackMode> _soundtrackMode;
        private static ConfigEntry<float> _soundtrackVolume;
        private static ConfigEntry<bool> _loopMedia;
        private static ConfigEntry<bool> _enableMediaAudio;
        private static ConfigEntry<bool> _useMediaLengthAsDuration;
        private static ConfigEntry<string> _perMonitorMediaPool;
        private static ConfigEntry<int> _maxConcurrentMediaPlayers;
        private static ConfigEntry<bool> _enableUnlockAnnouncement;
        private static ConfigEntry<float> _unlockAnnouncementSeconds;
        private static ConfigEntry<bool> _announceOnBothMonitors;
        private static ConfigEntry<bool> _rewardsCeremonyEnabled;
        private static ConfigEntry<bool> _ceremonyMirrorBothMonitors;
        private static ConfigEntry<float> _ceremonyTypewriterSecondsPerChar;
        private static ConfigEntry<bool> _ceremonyLineConfirmSting;
        private static ConfigEntry<bool> _ceremonyRestoreStatic;
        // [Quotas 10 And Later], paid for each completed quota from QuotaRewardPass.FirstRepeatingQuota on.
        private static QuotaRewardOptions _repeatingReward;

        internal static void LogMilestoneWarning(string message) => _log?.LogWarning(message);

        /// <summary>
        /// Options of quota <paramref name="quota"/>, only when progression is on and the quota's
        /// Mode grants rewards: DeadlineDays and ForceRoute apply only then.
        /// </summary>
        internal static bool TryGetMilestoneOptions(int quota, out QuotaMilestoneOptions options)
        {
            if (_enabled?.Value == true && Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone) &&
                milestone != null && milestone.Mode.Value.GrantsRewards())
            {
                options = milestone.Options;
                return true;
            }
            options = null;
            return false;
        }

        /// <summary>Host-side live deadline days for a period quota; 0 when progression is off or the quota's Mode grants no rewards.</summary>
        internal static int HostDeadlineDaysForPeriod(int periodQuota) =>
            TryGetMilestoneOptions(periodQuota, out QuotaMilestoneOptions options) ? options.EffectiveDeadlineDays : 0;

        internal static string MediaDirectory => Path.Combine(Y4NGZCompanyPaths.LocalDataDir, "MonitorTakeovers");
        internal static bool ProgressionEnabled => _enabled?.Value == true;
        internal static bool RandomizeDialogue => _randomizeDialogue?.Value == true;
        internal static bool LoopVideo => _loopMedia?.Value != false;
        internal static bool PlayVideoSound => _enableMediaAudio?.Value == true;
        internal static bool HoldForWholeVideo => _useMediaLengthAsDuration?.Value == true;
        internal static bool EnableUnlockAnnouncement => _enableUnlockAnnouncement?.Value != false;
        internal static float UnlockAnnouncementSeconds => _unlockAnnouncementSeconds?.Value ?? 4.5f;
        internal static bool AnnounceOnBothMonitors => _announceOnBothMonitors?.Value == true;
        internal static bool RewardsCeremonyEnabled => _rewardsCeremonyEnabled?.Value != false;
        internal static bool CeremonyMirrorBothMonitors => _ceremonyMirrorBothMonitors?.Value != false;
        internal static float CeremonyTypewriterSecondsPerChar =>
            Mathf.Clamp(_ceremonyTypewriterSecondsPerChar?.Value ?? 0.03f, 0.005f, 0.2f);
        internal static bool CeremonyLineConfirmSting => _ceremonyLineConfirmSting?.Value != false;
        internal static bool CeremonyRestoreStatic => _ceremonyRestoreStatic?.Value != false;
        internal static TakeoverSoundtrackMode SoundtrackMode => _soundtrackMode?.Value ?? TakeoverSoundtrackMode.Off;
        internal static float SoundtrackVolume => Mathf.Clamp01(_soundtrackVolume?.Value ?? 0.8f);
        // Per-monitor media. A blank list is the shipped default and keeps the single-source
        // takeover: one player, one RenderTexture, one source on every face. A non-empty list
        // turns it on.
        internal static bool PerMonitorMediaConfigured => PerMonitorMediaPool().Length > 0;
        internal static int MaxVideosAtOnce =>
            Mathf.Clamp(_maxConcurrentMediaPlayers?.Value ?? 3, 1, 6);
        internal static string[] PerMonitorMediaPool() => SplitSemicolonList(_perMonitorMediaPool?.Value);

        internal static void Initialize(ConfigFile config, ManualLogSource log)
        {
            _log = log;
            _enabled = config.Bind(MonitorTakeoverConfigSchemaMigration.GeneralSection, "EnableQuotaProgression", true,
                "Enable quota-based unlock gates, rewards, and takeover presentation.");
            _retryPending = config.Bind(MonitorTakeoverConfigSchemaMigration.GeneralSection, "RetryPendingOptionalRewards", true,
                "Retry optional rewards such as tokens when their provider becomes available later.");
            _randomizeDialogue = config.Bind(MonitorTakeoverConfigSchemaMigration.PresentationSection, "RandomizeDialogue", false,
                "Choose configured dialogue from any quota whose Mode is not Nothing instead of attaching dialogue to its quota.");
            _randomizeWithoutReplacement = config.Bind(MonitorTakeoverConfigSchemaMigration.PresentationSection, "RandomizeWithoutReplacement", true,
                "When randomizing, use every available passage once before the deterministic pool repeats.");
            // Player-readable names. Every description says what the setting layers over or
            // replaces.
            _defaultMediaFile = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "MediaForAllQuotas", string.Empty,
                "Video (MP4), image (PNG or JPG), or full YouTube link shown on the ship monitors by every quota that leaves its own Media setting blank. A quota's own quotaN.mp4 in BepInEx/config/Y4NGZCompany/MonitorTakeovers wins over this. A blank value first plays takeover.mp4 from the same folder when that file is there, with no config edit. Blank shows the built-in Y4NGZ video. Files go in BepInEx/config/Y4NGZCompany/MonitorTakeovers and every player needs an identical copy or they see the built-in video; a YouTube link is downloaded and cached by each player in the background.");
            _loopMedia = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "LoopVideo", true,
                "Restart your video from the beginning if it ends before the takeover does.");
            _enableMediaAudio = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "PlayVideoSound", false,
                "Play the sound from your own video on top of the takeover's built-in audio (the alarm, the drone, and the voice lines). Off by default so it does not talk over the dialogue. The built-in video never plays its own sound, and a playing Soundtrack mutes this.");
            _useMediaLengthAsDuration = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "HoldForWholeVideo", false,
                "Keep the monitors taken over until your video finishes instead of for Takeover Duration seconds. Only applies to a video you supply (local MP4 or YouTube link); capped at 30 minutes.");
            // Default blank, so an untouched profile keeps the single-source takeover. The list
            // is semicolon-separated because a YouTube link may legally contain a comma, which
            // the other list keys here use as a separator.
            _perMonitorMediaPool = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "MediaPerMonitor", string.Empty,
                "Show a different video or image on each ship monitor. Semicolon-separated list of files from BepInEx/config/Y4NGZCompany/MonitorTakeovers and/or full YouTube links (semicolons, because a link can contain a comma). Leave blank for one shared video on every monitor, chosen by the quota's Media setting and MediaForAllQuotas. Files need an identical copy on every player; links are cached by each player. Example: clip1.mp4;https://youtu.be/abc;poster.png");
            _maxConcurrentMediaPlayers = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "MaxVideosAtOnce", 3,
                new ConfigDescription(
                    "How many videos may play at the same time when MediaPerMonitor lists several. Extra monitors repeat the videos already playing. Lower this if per-monitor takeovers stutter.",
                    new AcceptableValueRange<int>(1, 6)));
            _allowYoutube = config.Bind(MonitorTakeoverConfigSchemaMigration.MediaSection, "Allow YouTube takeover videos", true,
                "On: this PC downloads yt-dlp from github.com/yt-dlp/yt-dlp and, when FFmpeg is not on PATH, FFmpeg (the ffbinaries build on github.com) into BepInEx/cache/Y4NGZMonitorTakeover, and runs them to fetch the YouTube links used as takeover media, soundtracks or MediaPerMonitor entries. Off: neither is downloaded or run on this PC, a YouTube link shows the built-in video (a soundtrack link plays nothing) and a tip says so once. Each player sets this for their own PC.");
            // Before the startup prefetch below, which the switch gates.
            YoutubeVideoResolver.SetAllowed(_allowYoutube.Value);
            _allowYoutube.SettingChanged += (sender, args) => YoutubeVideoResolver.SetAllowed(_allowYoutube.Value);
            _mumbleAudioFiles = config.Bind(MonitorTakeoverConfigSchemaMigration.AudioSection, "VoiceFiles", string.Empty,
                "Your own voice clips, replacing the built-in mumbled voice lines that repeat in random order, through the ship-speaker filter, under the typed dialogue. Not synchronized narration: for one whole recording use Soundtrack instead. Full file names with extensions, MP3, WAV or OGG only (no links), separated by commas, so a file name cannot contain a comma. Up to 12 files of at most 32 MiB each, in BepInEx/config/Y4NGZCompany/MonitorTakeovers of the active profile. Used for every quota whose own VoiceFiles is blank or unusable. Every player needs an identical copy; a file that is missing, different or unreadable for a player is skipped for them while their other files still play, and they hear the built-in voices only when none of the files is usable.");
            _alarmAudioFile = config.Bind(MonitorTakeoverConfigSchemaMigration.AudioSection, "AlarmFile", string.Empty,
                "One file that replaces the built-in broadcast-hijack sting at the start of the takeover. Full file name with extension, MP3, WAV or OGG only, at most 32 MiB, in the same folder as VoiceFiles. Used for every quota whose own AlarmFile is blank or unusable. A player without a usable identical copy hears the built-in hijack sting.");
            // Takeover soundtrack. Default Off, so an untouched profile keeps the built-in bed.
            _soundtrackSource = config.Bind(MonitorTakeoverConfigSchemaMigration.AudioSection, "Soundtrack", string.Empty,
                "Music for the whole takeover: a full file name with extension (MP3, WAV or OGG, at most 32 MiB) from BepInEx/config/Y4NGZCompany/MonitorTakeovers of the active profile, or a full YouTube link. It loops for as long as the takeover lasts and never makes the takeover longer. Does nothing while SoundtrackMode is Off. Used for every quota whose own Soundtrack is blank or unusable. A file needs an identical copy on every player; a link is downloaded and cached by each player.");
            _soundtrackMode = config.Bind(MonitorTakeoverConfigSchemaMigration.AudioSection, "SoundtrackMode", TakeoverSoundtrackMode.Off,
                "Off: no soundtrack; the takeover audio plays as usual, including your AlarmFile and VoiceFiles. Mix: the Soundtrack plays on top of that audio. Replace: only the Soundtrack plays, and the power-down whine, alarm, drone and voice lines are silenced, built-in or your own AlarmFile and VoiceFiles alike. If a Replace soundtrack cannot start or fails while playing, the drone and voice lines return for the rest of that takeover.");
            _soundtrackVolume = config.Bind(MonitorTakeoverConfigSchemaMigration.AudioSection, "SoundtrackVolume", 0.8f,
                new ConfigDescription("Volume of the Soundtrack only (0 = silent, 1 = full). 0 is deliberate silence, so Replace at 0 still silences the takeover audio. Does not affect VoiceVolume or the alarm.", new AcceptableValueRange<float>(0f, 1f)));
            _enableUnlockAnnouncement = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "EnableUnlockAnnouncement", true,
                "After the takeover ends, show the quota's new unlocks and grants on the left large ship monitor.");
            _unlockAnnouncementSeconds = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "UnlockAnnouncementSeconds", 4.5f,
                new ConfigDescription("Seconds the unlock announcement stays on the monitor.", new AcceptableValueRange<float>(2f, 15f)));
            _announceOnBothMonitors = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "AnnounceOnBothMonitors", false,
                "Also show the unlock announcement on the right large ship monitor.");
            _rewardsCeremonyEnabled = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "RewardsCeremonyEnabled", true,
                "Present the unlock announcement as a ceremony: each reward line types out with a tick per step and a confirm when it lands, and the display hold starts after typing finishes.");
            _ceremonyMirrorBothMonitors = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "CeremonyMirrorBothMonitors", true,
                "During the rewards ceremony, mirror the announcement onto the right large ship monitor as well.");
            _ceremonyTypewriterSecondsPerChar = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "CeremonyTypewriterSecondsPerChar", 0.03f,
                new ConfigDescription("Seconds each typed character takes during the rewards ceremony.", new AcceptableValueRange<float>(0.005f, 0.2f)));
            _ceremonyLineConfirmSting = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "CeremonyLineConfirmSting", true,
                "Play a confirm sting as each reward line finishes typing.");
            _ceremonyRestoreStatic = config.Bind(MonitorTakeoverConfigSchemaMigration.RewardsCeremonySection, "CeremonyRestoreStatic", true,
                "End the rewards ceremony with a brief CRT static burst before the monitors return to their normal views instead of a hard cut.");

            Directory.CreateDirectory(MediaDirectory);
            Milestones.Clear();
            for (int quota = 1; quota < QuotaRewardPass.FirstRepeatingQuota; quota++)
                Milestones[quota] = new QuotaMilestoneConfig(config, quota, _log);
            _repeatingReward = QuotaRewardOptions.BindRepeating(config,
                message => LogMilestoneWarning("[" + MonitorTakeoverConfigSchemaMigration.RepeatingQuotaSection + "] " + message));
            // Every peer prefetches its own configured YouTube links at startup so a
            // modpack-shared config has the video cached long before the first
            // takeover; a link only the host knows still prefetches on the payload
            // broadcast at rollover.
            if (_enabled.Value)
            {
                YoutubeVideoResolver.Prefetch(_defaultMediaFile?.Value);
                // A soundtrack link is the same kind of background download and gets the same
                // head start; Prefetch ignores anything that is not a YouTube link.
                YoutubeVideoResolver.Prefetch(_soundtrackSource?.Value);
                foreach (QuotaMilestoneConfig milestone in Milestones.Values)
                {
                    if (!milestone.Mode.Value.UsesQuotaDialogueAndMedia()) continue;
                    YoutubeVideoResolver.Prefetch(milestone.MediaFile.Value);
                    YoutubeVideoResolver.Prefetch(milestone.Options.Soundtrack.Value);
                }
                // Every pool link gets the same head start, so a per-monitor takeover is
                // not the first thing that discovers a link has never been downloaded.
                foreach (string entry in PerMonitorMediaPool())
                    YoutubeVideoResolver.Prefetch(entry);
                WarnOnCommaSeparatedMediaPool();
            }
            WriteEffectiveAudit();
            EnsureModuleWiring();
            TakeoverMediaNoticeHub.Initialize();
        }

        // -- Y4NGZCore module wiring ---------------------------------------------

        private static ModuleGate _moduleGate;
        private static ModulePresentationPolicy _modulePresentationPolicy;
        private static bool _rolloverSubscribed;

        /// <summary>
        /// Publishes this module's neutral surfaces and subscribes to the one host-authoritative
        /// rollover event. Idempotent, and safe to call before any lobby exists.
        /// </summary>
        internal static void EnsureModuleWiring()
        {
            if (_moduleGate == null)
            {
                _moduleGate = new ModuleGate();
                _modulePresentationPolicy = new ModulePresentationPolicy();
                ModuleCapabilityRegistry.Register(ModuleCapabilities.QuotaUnlocks, _moduleGate);
                ModuleCapabilityRegistry.Register(
                    ModuleCapabilities.QuotaPresentationPolicy, _modulePresentationPolicy);
            }

            if (_rolloverSubscribed)
                return;
            _rolloverSubscribed = true;

            // Milestone evaluation is a subscriber, not a patch-site call. The publisher
            // guarantees one delivery per rollover after the game has applied it, so this runs
            // exactly once and reads a payload that cannot race timesFulfilledQuota.
            QuotaRolloverNotifications.QuotaRolloverFinalized += OnQuotaRolloverFinalized;

            // A provider appearing is the other way a deferred reward gets paid. The periodic
            // retry pass would find it within five seconds anyway; this makes turning the fuel
            // system on feel immediate rather than eventual, and costs one ledger read.
            QuotaRewardBroker.RewardProviderAvailable += OnRewardProviderAvailable;
        }

        /// <summary>
        /// This module's <see cref="IQuotaUnlockGate"/>. Every member forwards to the same
        /// per-category logic the typed methods used, so the gate and the direct calls can never
        /// disagree.
        /// </summary>
        private sealed class ModuleGate : IQuotaUnlockGate
        {
            public bool IsFeatureUnlocked(string category, string stableId, int completedQuotas)
            {
                switch (category)
                {
                    case QuotaUnlockCategories.Assignment:
                        return IsContractUnlocked(stableId, completedQuotas);
                    case QuotaUnlockCategories.ShipUpgrade:
                        return IsShipUpgradePurchaseUnlocked(stableId, completedQuotas);
                    case QuotaUnlockCategories.Constellation:
                        return IsConstellationUnlocked(stableId, completedQuotas);
                    case QuotaUnlockCategories.Suit:
                        return IsSuitUnlocked(stableId);
                    case QuotaUnlockCategories.StoreItem:
                        return IsStoreItemUnlocked(stableId);
                    case QuotaUnlockCategories.Moon:
                        return IsMoonUnlocked(stableId);
                    // An unknown category gates nothing, matching the contract's rule for an
                    // unknown ID: the configuration lists what is held back, and silence means
                    // "not gated".
                    default:
                        return true;
                }
            }

            public bool TryGetUnlockQuota(string category, string stableId, out int quota)
            {
                if (category == QuotaUnlockCategories.Constellation)
                    return TryGetConstellationUnlockQuota(stableId, out quota);
                if (category == QuotaUnlockCategories.Moon)
                    return TryGetMoonUnlockQuota(stableId, out quota);

                quota = 0;
                return false;
            }
        }

        /// <summary>
        /// The one presentation-policy read the ship monitor row makes of this module.
        /// </summary>
        private sealed class ModulePresentationPolicy : IQuotaPresentationPolicy
        {
            public bool RewardsCeremonyEnabled => QuotaProgressionRegistry.RewardsCeremonyEnabled;
        }

        private static string ReadDialogue(QuotaMilestoneConfig milestone)
        {
            if (milestone == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(milestone.DialogueFile.Value) && TryResolveFile(milestone.DialogueFile.Value, ".txt", out string path))
            {
                try
                {
                    if (new FileInfo(path).Length > 64 * 1024)
                    {
                        _log?.LogWarning($"Quota {milestone.Quota} dialogue file exceeds 64 KB; using inline/built-in dialogue.");
                    }
                    else return File.ReadAllText(path).Trim();
                }
                catch (Exception ex) { _log?.LogWarning($"Quota {milestone.Quota} dialogue file failed: {ex.Message}"); }
            }
            return (milestone.Dialogue.Value ?? string.Empty).Replace("\\n", "\n").Trim();
        }

        /// <summary>
        /// The takeover media <paramref name="configured"/> names, on this peer: a YouTube link from
        /// this PC's video cache, or a file in the takeover folder that
        /// <see cref="TakeoverMediaFiles.Accept"/> lets this peer play (byte-identical to the host's
        /// <paramref name="expectedHash"/>, or this PC's own pick by name). False with the problem,
        /// and for a file that cannot be used its reason, otherwise. A blank value is the built-in
        /// video, not a problem, so callers do not ask for it. Never logs.
        /// </summary>
        internal static bool TryResolveTakeoverMedia(string configured, string expectedHash, TakeoverMediaSource source,
            out string path, out TakeoverMediaProblem problem, out string reason)
        {
            path = null;
            bool link = YoutubeVideoResolver.IsYoutubeUrl(configured);
            string located = null;
            string detail = null;
            TakeoverAudioFileStatus status = link
                ? TakeoverAudioFileStatus.Accepted
                : TakeoverMediaFiles.Locate(MediaDirectory, configured, TakeoverMediaFiles.Extensions, out located, out detail);
            if (!TakeoverMediaFiles.Accept(link, source, NetworkRole.IsServerFlagSet(), expectedHash, status, detail,
                    () => ComputeSha256(located), out problem, out reason))
                return false;
            if (!link)
            {
                path = located;
                return true;
            }

            if (!YoutubeVideoResolver.IsAllowed)
                problem = TakeoverMediaProblem.YoutubeOff;
            else if (!YoutubeVideoResolver.TryGetCachedVideo(configured, out path))
                problem = TakeoverMediaProblem.YoutubeNotReady;
            else
                return true;
            return false;
        }

        /// <summary>
        /// The takeover media for <paramref name="quota"/> in the order <see cref="TakeoverMediaPicker"/>
        /// sets. A drop-in counts when a file of exactly that name is in the takeover folder; whether
        /// it can be used is decided where it plays, which reports it when it cannot.
        /// </summary>
        private static TakeoverMediaPick PickTakeoverMedia(int quota)
        {
            bool quotaUsesMedia = Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone)
                && milestone != null && milestone.Mode.Value.UsesQuotaDialogueAndMedia();
            string folder = MediaDirectory;
            return TakeoverMediaPicker.Pick(quota, quotaUsesMedia, quotaUsesMedia ? milestone.MediaFile.Value : null,
                _defaultMediaFile?.Value, name => File.Exists(Path.Combine(folder, name)));
        }

        private static bool TryResolveFile(string configured, string extension, out string path) =>
            TryResolveFile(configured, new[] { extension }, out path, out _, out _);

        private static bool TryResolveFile(string configured, string[] extensions, out string path,
            out TakeoverAudioFileStatus status, out string detail)
        {
            // The same sandbox the takeover audio files use, which contains a malformed
            // name or an IO failure as a rejection instead of throwing out of a payload build.
            status = TakeoverMediaFiles.Locate(MediaDirectory, configured, extensions, out path, out detail);
            if (status == TakeoverAudioFileStatus.TooLarge)
                _log?.LogWarning($"Configured takeover media '{Path.GetFileName(configured.Trim())}' exceeds the size limit.");
            return status == TakeoverAudioFileStatus.Accepted;
        }

        // ── Loose-file takeover audio overrides ───────────────────────────────
        // Resolution, sandboxing, size and hash rules for AlarmFile, VoiceFiles and a
        // local Soundtrack live in TakeoverAudioPolicy, shared by the host's publish and every
        // client's acceptance. TakeoverAudioOverrides turns the accepted files into clips.

        private static string[] SplitList(string value) => TakeoverAudioPolicy.SplitList(value);

        /// <summary>
        /// The per-monitor pool separator. Semicolon, not comma: a YouTube link may
        /// legally carry a comma in a query parameter, and splitting on one would cut a link
        /// in half and drop both pieces as unresolvable.
        /// </summary>
        internal static string[] SplitSemicolonList(string value) => (value ?? string.Empty)
            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .ToArray();

        /// <summary>
        /// The hash half of the per-monitor pool, split so that index <c>i</c> still belongs to
        /// pool entry <c>i</c>. Empty entries are kept deliberately: a YouTube entry publishes
        /// no hash, and dropping its empty slot would shift every later hash onto the wrong file.
        /// </summary>
        internal static string[] SplitSemicolonListPreservingEmpty(string value)
        {
            string raw = value ?? string.Empty;
            if (raw.Length == 0) return Array.Empty<string>();
            return raw.Split(';').Select(item => item.Trim()).ToArray();
        }

        /// <summary>
        /// The other list keys in this file are comma-separated, so a comma-separated pool is
        /// the obvious mistake to make. It is not an error — a single filename containing a
        /// comma is legal — so this is one warning, not a rejection.
        /// </summary>
        private static void WarnOnCommaSeparatedMediaPool()
        {
            string configured = _perMonitorMediaPool?.Value ?? string.Empty;
            if (configured.IndexOf(';') >= 0 || configured.IndexOf(',') < 0) return;
            if (SplitList(configured).Length < 2) return;
            _log?.LogWarning(
                "[QuotaProgression] MediaPerMonitor looks comma-separated; this key uses ';' so that a "
                + "YouTube link containing a comma stays intact. The whole value is being read as one entry.");
        }

        private static void WriteEffectiveAudit()
        {
            try
            {
                string path = Y4NGZCompanyPaths.LocalDataFile("quota-progression-effective.tsv");
                var lines = new List<string>
                {
                    "quota\tmode\tname\tdialogue\tmedia\tcontracts\tupgrades\tconstellations\tmoons\tsuits\tstore_items\ttokens_per_player\tgroup_credits\tship_fuel\tdeadline_days\tforce_route\tgrant_items\tgrant_ship_upgrade\talarm_file\tvoice_files\tsoundtrack\tmedia_pick"
                };
                foreach (QuotaMilestoneConfig milestone in Milestones.Values.OrderBy(m => m.Quota))
                {
                    string dialogueSource = !string.IsNullOrWhiteSpace(milestone.DialogueFile.Value)
                        ? "file:" + milestone.DialogueFile.Value
                        : (!string.IsNullOrWhiteSpace(milestone.Dialogue.Value) ? "inline" : "built-in");
                    lines.Add(string.Join("\t", new[]
                    {
                        milestone.Quota.ToString(),
                        milestone.Mode.Value.ToString(),
                        EscapeAudit(milestone.Name.Value),
                        EscapeAudit(dialogueSource),
                        EscapeAudit(milestone.MediaFile.Value),
                        EscapeAudit(string.Join(",", milestone.Contracts)),
                        EscapeAudit(string.Join(",", milestone.Upgrades)),
                        EscapeAudit(string.Join(",", milestone.Constellations)),
                        EscapeAudit(string.Join(",", milestone.Moons)),
                        EscapeAudit(string.Join(",", milestone.Suits)),
                        EscapeAudit(string.Join(",", milestone.StoreItems)),
                        milestone.Rewards.GrantTokensPerPlayer.Value.ToString(),
                        milestone.Rewards.GrantGroupCredits.Value.ToString(),
                        milestone.Rewards.GrantShipFuel.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        milestone.Options.EffectiveDeadlineDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        EscapeAudit(milestone.Options.ForceRoute.Value),
                        EscapeAudit(milestone.Rewards.Grants.GrantItems.Value),
                        EscapeAudit(milestone.Rewards.Grants.GrantShipUpgrade.Value),
                        EscapeAudit(milestone.Options.AlarmFile.Value),
                        EscapeAudit(milestone.Options.VoiceFiles.Value),
                        EscapeAudit(milestone.Options.Soundtrack.Value),
                        // The media the pick order chooses for this quota, drop-ins included, as of now.
                        EscapeAudit(TakeoverMediaPicker.DescribeForAudit(PickTakeoverMedia(milestone.Quota)))
                    }));
                }
                // Shared takeover keys are not per-quota, so they follow the
                // milestone table as a second two-column block.
                lines.Add(string.Empty);
                lines.Add("shared_key\tvalue");
                lines.Add("MediaForAllQuotas\t" + EscapeAudit(_defaultMediaFile?.Value));
                lines.Add("VoiceFiles\t" + EscapeAudit(_mumbleAudioFiles?.Value));
                lines.Add("AlarmFile\t" + EscapeAudit(_alarmAudioFile?.Value));
                lines.Add("Soundtrack\t" + EscapeAudit(_soundtrackSource?.Value));
                lines.Add("SoundtrackMode\t" + SoundtrackMode);
                lines.Add("SoundtrackVolume\t" + SoundtrackVolume.ToString(System.Globalization.CultureInfo.InvariantCulture));
                lines.Add("MediaPerMonitor\t" + EscapeAudit(_perMonitorMediaPool?.Value));
                lines.Add("MaxVideosAtOnce\t" + MaxVideosAtOnce);
                // The repeating reward is one section for every quota from 10 on, so it
                // follows as its own two-column block.
                lines.Add(string.Empty);
                lines.Add("repeating_reward_key\tvalue");
                lines.Add("GrantTokensPerPlayer\t" + _repeatingReward.GrantTokensPerPlayer.Value);
                lines.Add("GrantGroupCredits\t" + _repeatingReward.GrantGroupCredits.Value);
                lines.Add("GrantShipFuel\t" + _repeatingReward.GrantShipFuel.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                lines.Add("GrantItems\t" + EscapeAudit(_repeatingReward.Grants.GrantItems.Value));
                lines.Add("GrantShipUpgrade\t" + EscapeAudit(_repeatingReward.Grants.GrantShipUpgrade.Value));
                File.WriteAllLines(path, lines);
                _log?.LogInfo($"Quota progression effective audit written to '{path}' ({Milestones.Count} milestones).");
            }
            catch (Exception ex) { _log?.LogWarning($"Quota progression effective audit failed: {ex.Message}"); }
        }

        private static string EscapeAudit(string value) => (value ?? string.Empty).Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
    }
}
