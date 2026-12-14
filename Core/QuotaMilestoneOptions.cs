using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// The per-quota <c>[Quota N]</c> keys bound outside <c>QuotaMilestoneConfig</c>'s own
    /// list: the Mode, Name and reward-amount binds, the four milestone keys (deadline days,
    /// forced route, and the item and ship-upgrade grants of <see cref="QuotaGrantLists"/>) and
    /// the three audio keys (AlarmFile, VoiceFiles, Soundtrack) an instance holds. Unity-free, so
    /// the headless suite binds exactly what the plugin binds. The milestone values are parsed
    /// once at bind and again only when an entry changes, never per frame; the audio keys are
    /// read live when a takeover's audio is published (<see cref="QuotaAudioKeys"/>). The
    /// caller's <c>warn</c> receives section-free text and adds its own "[Quota N] " prefix.
    /// </summary>
    internal sealed class QuotaMilestoneOptions
    {
        internal ConfigEntry<int> DeadlineDays { get; private set; }
        internal ConfigEntry<string> ForceRoute { get; private set; }
        internal QuotaGrantLists Grants { get; private set; }
        internal ConfigEntry<string> AlarmFile { get; private set; }
        internal ConfigEntry<string> VoiceFiles { get; private set; }
        internal ConfigEntry<string> Soundtrack { get; private set; }

        private string _routeName = string.Empty;

        internal int EffectiveDeadlineDays => QuotaMilestoneGrantParser.ClampDeadlineDays(DeadlineDays.Value);
        internal string ForcedRouteName => _routeName;

        private QuotaMilestoneOptions() { }

        // An unparseable value is BepInEx's to report: ConfigEntryBase.SetSerializedValue logs a
        // Warning naming "<section>.Mode" and the entry keeps its default. A number that names no
        // Mode parses without that Warning, so it is reported here and set back to the default.
        internal static ConfigEntry<QuotaMode> BindMode(ConfigFile config, string section, ManualLogSource log)
        {
            ConfigEntry<QuotaMode> entry = config.Bind(section, "Mode", QuotaMode.TakeoverAndRewards,
                "What completing this quota does.\n"
                + "TakeoverAndRewards: the monitor takeover plays, then the reward screen shows this quota's rewards and unlocks.\n"
                + "RewardsOnly: no takeover; the rewards and unlocks still apply, and the reward screen shows when the ship reaches orbit.\n"
                + "TakeoverOnly: the takeover plays with this quota's own dialogue and media; this quota grants and unlocks nothing and adds nothing to the reward screen.\n"
                + "Nothing: no takeover, rewards, unlocks or reward screen.\n"
                + "While EnableQuotaProgression is off, every quota plays the takeover, whatever its Mode, but pays no rewards, and its reward screen shows only another mod's constellation unlocks, if any.");
            if (!Enum.IsDefined(typeof(QuotaMode), entry.Value))
            {
                log?.LogWarning($"[{section}] Mode value {(int)entry.Value} is not TakeoverAndRewards, RewardsOnly, TakeoverOnly or Nothing; using TakeoverAndRewards.");
                entry.Value = (QuotaMode)entry.DefaultValue;
            }
            return entry;
        }

        internal static ConfigEntry<string> BindName(ConfigFile config, string section) =>
            config.Bind(section, "Name", string.Empty,
                "Shown in capitals as the reward screen's title, with QUOTA N under it. Blank shows QUOTA N. A long name is shrunk to fit, then ends in an ellipsis.");

        // The three reward amounts. QuotaRewardOptions.BindRepeating binds them with its own
        // descriptions; the default is the [Quota N] description.
        internal static ConfigEntry<int> BindGrantTokensPerPlayer(ConfigFile config, string section,
            string description = "Tokens granted once per eligible player through Y4NGZUpgrades.") =>
            config.Bind(section, "GrantTokensPerPlayer", 0,
                new ConfigDescription(description, new AcceptableValueRange<int>(0, 1000)));

        internal static ConfigEntry<int> BindGrantGroupCredits(ConfigFile config, string section,
            string description = "Group credits granted once when this quota completes.") =>
            config.Bind(section, "GrantGroupCredits", 100,
                new ConfigDescription(description, new AcceptableValueRange<int>(0, 100000)));

        internal static ConfigEntry<float> BindGrantShipFuel(ConfigFile config, string section,
            string description = "Ship fuel granted once when this quota completes.") =>
            config.Bind(section, "GrantShipFuel", 0f,
                new ConfigDescription(description, new AcceptableValueRange<float>(0f, 1000f)));

        internal static QuotaMilestoneOptions Bind(ConfigFile config, string section, Action<string> warn)
        {
            var options = new QuotaMilestoneOptions();
            options.DeadlineDays = config.Bind(section, "DeadlineDays", 0,
                new ConfigDescription("Days the crew gets to meet this quota. 0 uses the game's own deadline. Quota 1 applies on a new save and after being fired; later quotas apply when the previous quota is completed. Used only when Mode is TakeoverAndRewards or RewardsOnly.",
                    new AcceptableValueRange<int>(0, QuotaMilestoneGrantParser.MaxDeadlineDays)));
            options.ForceRoute = config.Bind(section, "ForceRoute", string.Empty,
                "Moon name as the terminal shows it (for example Titan). After this quota's ceremony the only allowed route is that moon until the crew lands there once. Empty means no forced route; an unknown name is logged and ignored. Used only when Mode is TakeoverAndRewards or RewardsOnly.");
            options.Grants = QuotaGrantLists.Bind(config, section,
                "Items placed in the ship on the next landing after this quota is completed, as Name|count;Name|count (a bare Name means 1, count 1-20). Empty grants nothing; bad or duplicate entries are logged and skipped. Used only when Mode is TakeoverAndRewards or RewardsOnly.",
                "Ship upgrades granted for free (one level each) when this quota is completed, as Name;Name. Empty grants nothing; bad or duplicate entries are logged and skipped. Used only when Mode is TakeoverAndRewards or RewardsOnly.",
                warn);
            options.AlarmFile = config.Bind(section, QuotaAudioKeys.AlarmKey, string.Empty,
                "This quota's own alarm: one MP3, WAV or OGG file (at most 32 MiB) in BepInEx/config/Y4NGZCompany/MonitorTakeovers, as AlarmFile in [Audio]. Blank, or a file the host cannot use, uses AlarmFile from [Audio].");
            options.VoiceFiles = config.Bind(section, QuotaAudioKeys.VoicesKey, string.Empty,
                "This quota's own voice clips, as VoiceFiles in [Audio]. Blank, or a list with no file the host can use, uses VoiceFiles from [Audio].");
            options.Soundtrack = config.Bind(section, QuotaAudioKeys.SoundtrackKey, string.Empty,
                "This quota's own soundtrack: a file or a full YouTube link, as Soundtrack in [Audio]. Plays only while SoundtrackMode in [Audio] is Mix or Replace, at SoundtrackVolume. Blank, or a file the host cannot use, uses Soundtrack from [Audio].");

            options.RefreshRoute();
            options.ForceRoute.SettingChanged += (s, e) => options.RefreshRoute();
            return options;
        }

        private void RefreshRoute() => _routeName = QuotaMilestoneGrantParser.NormalizeRouteName(ForceRoute.Value);
    }

    /// <summary>
    /// One section's GrantItems and GrantShipUpgrade, parsed at bind and again only when an entry
    /// changes, never per frame. The caller's <c>warn</c> receives section-free text.
    /// </summary>
    internal sealed class QuotaGrantLists
    {
        internal ConfigEntry<string> GrantItems { get; private set; }
        internal ConfigEntry<string> GrantShipUpgrade { get; private set; }

        private Action<string> _warn;
        private IReadOnlyList<QuotaItemGrant> _items = Array.Empty<QuotaItemGrant>();
        private IReadOnlyList<string> _upgrades = Array.Empty<string>();

        internal IReadOnlyList<QuotaItemGrant> Items => _items;
        internal IReadOnlyList<string> ShipUpgrades => _upgrades;

        private QuotaGrantLists() { }

        internal static QuotaGrantLists Bind(
            ConfigFile config, string section, string itemsDescription, string upgradesDescription, Action<string> warn)
        {
            var grants = new QuotaGrantLists { _warn = warn };
            grants.GrantItems = config.Bind(section, "GrantItems", string.Empty, itemsDescription);
            grants.GrantShipUpgrade = config.Bind(section, "GrantShipUpgrade", string.Empty, upgradesDescription);
            grants.RefreshItems();
            grants.RefreshUpgrades();
            grants.GrantItems.SettingChanged += (s, e) => grants.RefreshItems();
            grants.GrantShipUpgrade.SettingChanged += (s, e) => grants.RefreshUpgrades();
            return grants;
        }

        private void RefreshItems() => _items = QuotaMilestoneGrantParser.ParseItems(GrantItems.Value, _warn);
        private void RefreshUpgrades() => _upgrades = QuotaMilestoneGrantParser.ParseUpgrades(GrantShipUpgrade.Value, _warn);
    }

    /// <summary>
    /// The five reward keys a section pays from: GrantTokensPerPlayer, GrantGroupCredits and
    /// GrantShipFuel through <see cref="QuotaMilestoneOptions"/>' amount binders, GrantItems and
    /// GrantShipUpgrade through <see cref="QuotaGrantLists"/>. Every <c>[Quota N]</c> section and
    /// <c>[Quotas 10 And Later]</c> bind them there, so both have the same key names, defaults,
    /// ranges and parsing; only the descriptions differ. A <c>[Quota N]</c> section binds the
    /// amounts beside its unlock keys and the two lists in <see cref="QuotaMilestoneOptions.Bind"/>,
    /// its key order in the file. Every value is read live when a spec is built.
    /// </summary>
    internal sealed class QuotaRewardOptions
    {
        internal readonly ConfigEntry<int> GrantTokensPerPlayer;
        internal readonly ConfigEntry<int> GrantGroupCredits;
        internal readonly ConfigEntry<float> GrantShipFuel;
        internal readonly QuotaGrantLists Grants;

        internal QuotaRewardOptions(
            ConfigEntry<int> tokens, ConfigEntry<int> credits, ConfigEntry<float> fuel, QuotaGrantLists grants)
        {
            GrantTokensPerPlayer = tokens;
            GrantGroupCredits = credits;
            GrantShipFuel = fuel;
            Grants = grants;
        }

        /// <summary>The live reward for <paramref name="quota"/>. Allocates nothing: the lists are the parsed caches.</summary>
        internal QuotaRewardSpec Spec(int quota) => new QuotaRewardSpec(
            quota, GrantGroupCredits.Value, GrantShipFuel.Value, GrantTokensPerPlayer.Value, Grants.Items, Grants.ShipUpgrades);

        /// <summary>
        /// <c>[Quotas 10 And Later]</c>: the five keys and nothing else, paid once for each completed
        /// quota from <see cref="QuotaRewardPass.FirstRepeatingQuota"/> on.
        /// </summary>
        internal static QuotaRewardOptions BindRepeating(ConfigFile config, Action<string> warn)
        {
            const string section = MonitorTakeoverConfigSchemaMigration.RepeatingQuotaSection;
            const string live = " Read live: a change applies to every quota not yet paid.";
            return new QuotaRewardOptions(
                QuotaMilestoneOptions.BindGrantTokensPerPlayer(config, section,
                    "Tokens granted once per eligible player through Y4NGZUpgrades for each completed quota from 10 on." + live),
                QuotaMilestoneOptions.BindGrantGroupCredits(config, section,
                    "Group credits granted once for each completed quota from 10 on." + live),
                QuotaMilestoneOptions.BindGrantShipFuel(config, section,
                    "Ship fuel granted once for each completed quota from 10 on." + live),
                QuotaGrantLists.Bind(config, section,
                    "Items placed in the ship on the next landing after each completed quota from 10 on, as Name|count;Name|count (a bare Name means 1, count 1-20). Empty grants nothing; bad or duplicate entries are logged and skipped." + live,
                    "Ship upgrades granted for free (one level each) for each completed quota from 10 on, as Name;Name. Empty grants nothing; bad or duplicate entries are logged and skipped." + live,
                    warn));
        }
    }
}
