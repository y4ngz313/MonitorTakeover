// TakeoverBootstrap.cs - LGUMonitorTakeover
// The presentation's entry point, config, asset bundle loading, and Harmony wiring.

using System;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Y4NGZCore.Diagnostics;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Bootstrap
{
    internal static class TakeoverBootstrap
    {
        // Monitor Takeover's own Harmony owner id. A shared id would let UnpatchSelf() in any
        // one DLL strip the others' patches, silently, whenever that DLL's host object died.
        public const string PLUGIN_GUID = Y4NGZCore.Lifecycle.ModuleHarmonyIds.MonitorTakeover;
        public const string PLUGIN_NAME = "Monitor Takeover";
        public const string PLUGIN_VERSION = MonitorTakeoverPlugin.Version;
        private const string BUNDLE_FILENAME = "monitortakeover.bundle";
        private const string LEGACY_BUNDLE_FILENAME = "monitortakeover.lethalbundle";

        // The takeover video ships as a loose mp4 beside this assembly and plays
        // through VideoPlayer.url. The VideoClip of the same name inside
        // monitortakeover.lethalbundle is never loaded: the bundle was built with
        // enableTranscoding = false, so that clip holds only the authoring
        // machine's source path and every Prepare elsewhere fails with
        //
        //   VideoPlayer cannot play clip : Assets/ModAssets/MonitorTakeover/
        //   y4ngz_monitor_takeover.mp4 — Cannot read file.
        private const string DEFAULT_VIDEO_FILENAME = "y4ngz_monitor_takeover.mp4";

        /// <summary>
        /// Absolute path to the loose takeover mp4, or null when the file is not
        /// deployed. Resolved once at load, next to this assembly — the same
        /// directory <see cref="FindBundlePath"/> probes, for the same reason.
        /// </summary>
        internal static string TakeoverVideoPath;

        internal static ManualLogSource Log;

        // The bundle handle is HELD for the process lifetime instead of being
        // unloaded once the assets are read.
        //
        // Every takeover AudioClip in monitortakeover.lethalbundle is a streaming
        // clip: the serialized object carries only the header (name, length,
        // channels), and the sample payload lives in the bundle's companion
        // `.resource` FSB, read on demand at the moment an AudioSource plays it.
        // `bundle.Unload(false)` keeps the loaded objects alive but closes the
        // archive mount those reads go through, so from that instant every clip
        // is a valid-looking object whose samples can never be fetched:
        //
        //   Closing file archive:/CAB-b9a5c03e.../CAB-b9a5c03e....resource
        //   Could not open file archive:/CAB-b9a5c03e.../...resource for read
        //   Failed reading FSB data for audio clip "mumble_05".
        //
        // That repeats on every mumble step while the clip still reports its
        // length (`playing 'mumble_05' (1.40s) isPlaying=False`): the media is in
        // the bundle, and unlike the takeover video nothing needs to ship loose.
        //
        // Holding the handle costs one mapped bundle for the session and is what
        // any clip-streaming consumer has to do. Nothing else may call Unload on
        // it; FindPreloadedBundle already returns this same instance were
        // LoadBundle ever re-entered.
        private static AssetBundle _bundle;

        // Cached assets from the bundle
        internal static AudioClip[] MumbleClips = Array.Empty<AudioClip>();

        // Config entries
        internal static ConfigEntry<bool>  CfgEnabled;
        internal static ConfigEntry<float> CfgTakeoverDuration;
        internal static ConfigEntry<float> CfgOrbitDelay;
        internal static ConfigEntry<float> CfgMumbleVolume;
        internal static ConfigEntry<float> CfgTypewriterSpeed;
        internal static ConfigEntry<bool>  CfgHideHUD;
        internal static ConfigEntry<bool>  CfgDimLights;
        internal static ConfigEntry<float> CfgLightDimIntensity;
        internal static ConfigEntry<bool>  CfgOverrideFifthMonitor;
        internal static ConfigEntry<string> CfgAdditionalMonitorNameTokens;
        internal static ConfigEntry<bool>  CfgVerboseLogging;

        // Harmony
        private static Harmony _harmony;
        private static ConfigFile Config;

        /// <summary>
        /// True once the takeover presentation initialized (enabled, bundle loaded,
        /// patches applied). The quota registry runs regardless, and only starts decoding a
        /// takeover's audio files on a peer where a takeover can actually play them.
        /// </summary>
        internal static bool PresentationActive { get; private set; }

        /// <summary>
        /// Why the presentation is not running, in words a player can act on; null
        /// while it runs. The DebugTools "Force Completed Quota" control reports it.
        /// </summary>
        internal static string PresentationUnavailableReason =>
            PresentationActive
                ? null
                : _presentationUnavailableReason ?? "Monitor Takeover did not finish starting; see the BepInEx log";

        private static string _presentationUnavailableReason;

        /// <summary>
        /// The load receipt's view of the presentation bundle, with no load: held now (Loaded); its
        /// file absent (Missing); its file present and the feature enabled but nothing mounted
        /// (Failed); its file present and the feature off by config (Later).
        /// </summary>
        internal static BundleState ReceiptState()
        {
            if (_bundle != null)
                return BundleState.Loaded;

            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (dir == null || FindBundlePath(dir, BUNDLE_FILENAME, LEGACY_BUNDLE_FILENAME) == null)
                return BundleState.Missing;
            return CfgEnabled != null && CfgEnabled.Value ? BundleState.Failed : BundleState.Later;
        }

        // --------------------------------------------------------------------
        internal static void Initialize(ConfigFile config, ManualLogSource logger, Harmony harmony)
        {
            Log = logger;

            Config = config;
            BindConfig();

            // Attach the forced-quota debug controller to this plugin's own persistent host so
            // Y4NGZDebugTools' "Force Completed Quota / Takeover" control reaches a live instance.
            // Before the two early returns below, so a disabled or bundle-less presentation
            // answers with PresentationUnavailableReason instead of a bare "Unavailable"; it
            // applies nothing while the presentation is off.
            QuotaTakeoverDebugController.EnsureAttached(MonitorTakeoverPlugin.CoroutineHost?.gameObject);

            if (!CfgEnabled.Value)
            {
                _presentationUnavailableReason = "Monitor Takeover is disabled in [General] Enabled";
                Log.LogInfo($"{PLUGIN_NAME} v{PLUGIN_VERSION} - disabled via config.");
                return;
            }

            TakeoverHudSettingsRows.Initialize();

            ResolveTakeoverVideoPath();

            if (!LoadBundle())
            {
                _presentationUnavailableReason = "the Monitor Takeover asset bundle failed to load";
                Log.LogError("Asset bundle failed to load - mod is disabled.");
                return;
            }

            _harmony = harmony ?? new Harmony(PLUGIN_GUID);
            _harmony.PatchAll(typeof(ShipSystems.Takeover.Patches));
            // The host-authoritative rollover leg subscribes to the QuotaRolloverFinalized event.
            // Subscribed here, behind the enable check and the bundle load, so a config-disabled
            // takeover arms nothing.
            ShipSystems.Takeover.Patches.EnsureRolloverSubscription();
            // Register the monitor-wall surface, the ship-layout subscription and the
            // claim probe before anything can publish a layout change or scan the wall.
            ShipSystems.Takeover.TakeoverMonitorOwnership.EnsureRegistered();
            QuotaUnlockAnnouncement.EnsureInstance();
            // Pre-synthesize procedural clips (hijack sting, 55 Hz CRT hum, static burst, tick)
            // and pre-allocate cached CRT static Texture2D frames once at startup (#2226 D1).
            CRTStatic.EnsurePrePrimed();

            PresentationActive = true;
            _presentationUnavailableReason = null;
            Log.LogInfo($"{PLUGIN_NAME} v{PLUGIN_VERSION} loaded. " +
                        $"Video file: {(TakeoverVideoPath != null ? "OK" : "MISSING")}, " +
                        $"Mumble clips: {MumbleClips.Length}/5.");
        }

        // Config
        private static void BindConfig()
        {
            // Plain sections. G/A/P are the section names MonitorTakeoverConfigSchemaMigration
            // owns. Before the first Bind below it renames an older file's keys to the names bound
            // here (schema 2) and removes the retired keys (schema 3), so an older profile's values
            // arrive under these (section, key) pairs.
            const string G = MonitorTakeoverConfigSchemaMigration.GeneralSection;
            const string A = MonitorTakeoverConfigSchemaMigration.AudioSection;
            const string P = MonitorTakeoverConfigSchemaMigration.PresentationSection;

            CfgEnabled = Config.Bind(G, "Enabled", true,
                "Master toggle. Set to false to completely disable the mod.");

            CfgTakeoverDuration = Config.Bind(G, "Takeover Duration", 11.0f,
                "Total seconds the monitor takeover lasts before reverting to normal.");

            CfgOrbitDelay = Config.Bind(G, "Orbit Delay", 4.0f,
                "Seconds to wait after the ship enters orbit before starting the takeover. "
                + "The takeover always waits at least 2 seconds, even at 0, so every player has time "
                + "to load its audio; the default of 4 is unaffected.");

            // The file key is "VoiceVolume"; the migration renames "Mumble Volume" to it. The field keeps its name.
            CfgMumbleVolume = Config.Bind(A, "VoiceVolume", 0.6f,
                new ConfigDescription("Volume of the mumbled voice lines that play under the typed dialogue (0 = silent, 1 = full). Replace them with your own files through VoiceFiles.",
                    new AcceptableValueRange<float>(0f, 1f)));

            CfgTypewriterSpeed = Config.Bind(P, "Typewriter Speed", 0.026f,
                "Seconds between characters in the typewriter dialogue effect. " +
                "Lower = faster. Default 0.026 reveals the longest dialogue ~2s before sequence ends.");

            CfgHideHUD = Config.Bind(P, "Hide HUD", true,
                "Hide all player HUD elements during the takeover.");

            CfgDimLights = Config.Bind(P, "Dim Lights", true,
                "Dim ship interior lights during the takeover.");

            CfgLightDimIntensity = Config.Bind(P, "Light Dim Intensity", 0.12f,
                new ConfigDescription(
                    "How dim the ship lights go (fraction of original intensity). " +
                    "Lower = darker.",
                    new AcceptableValueRange<float>(0f, 1f)));

            CfgOverrideFifthMonitor = Config.Bind(P, "Override Additional Monitors", true,
                "If true, any additional MeshRenderer under MonitorWall beyond the four known " +
                "monitor meshes is also overridden during takeover (catches small side screens).");

            CfgAdditionalMonitorNameTokens = Config.Bind(P, "Additional Monitor Name Tokens", string.Empty,
                "Optional comma-separated renderer or hierarchy-name filters for additional monitors. Empty overrides every detected extra monitor screen.");

            CfgVerboseLogging = Config.Bind(MonitorTakeoverConfigSchemaMigration.DiagnosticsSection, "Verbose Logging", false,
                "Log detailed bundle asset names during startup. Leave false for normal play.");
        }

        // Asset bundle loading
        private static string FindBundlePath(string dir, params string[] fileNames)
        {
            foreach (var fileName in fileNames)
            {
                var path = Path.Combine(dir, fileName);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        /// <summary>
        /// Locates the loose takeover mp4 next to this assembly.
        ///
        /// <para>Two candidates, in order: the plugin directory itself — where the
        /// csproj deploy step and <c>release\stage-all.ps1</c> both put it, beside
        /// monitortakeover.lethalbundle — and a <c>Video\</c> subfolder, which is
        /// what a player who tidied their profile by hand tends to create. Nothing
        /// else is probed: a wider search would find a stale copy in some other
        /// mod's folder and play it without ever saying which file it chose.</para>
        ///
        /// <para>Absent logs one warning here and nowhere else: the takeover
        /// still runs, and its monitors carry CRT static instead of the
        /// video.</para>
        /// </summary>
        private static void ResolveTakeoverVideoPath()
        {
            TakeoverVideoPath = null;
            try
            {
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(dir)) return;

                string[] candidates =
                {
                    Path.Combine(dir, DEFAULT_VIDEO_FILENAME),
                    Path.Combine(Path.Combine(dir, "Video"), DEFAULT_VIDEO_FILENAME)
                };

                foreach (string candidate in candidates)
                {
                    if (!File.Exists(candidate)) continue;
                    TakeoverVideoPath = Path.GetFullPath(candidate);
                    Log.LogInfo(
                        $"[LGUMonitorTakeover] Takeover video file: '{TakeoverVideoPath}'. " +
                        "This is played through VideoPlayer.url.");
                    return;
                }

                Log.LogWarning(
                    $"[LGUMonitorTakeover] '{DEFAULT_VIDEO_FILENAME}' was not found in '{dir}' or its Video\\ "
                    + "subfolder. The takeover monitors will show CRT static instead of the video. "
                    + "Deploy the mp4 beside Y4NGZMonitorTakeover.dll.");
            }
            catch (Exception ex)
            {
                TakeoverVideoPath = null;
                Log.LogWarning($"[LGUMonitorTakeover] Takeover video path probe failed: {ex.Message}");
            }
        }

        private static AssetBundle FindPreloadedBundle(string probeAssetName) =>
            Y4NGZCore.Assets.PluginAssets.FindLoadedBundle(
                bundle => TakeoverBundleProbe.HasAsset(bundle.GetAllAssetNames(), probeAssetName));

        private static T LoadFirstAsset<T>(AssetBundle bundle, params string[] assetNames)
            where T : UnityEngine.Object
        {
            foreach (var assetName in assetNames)
            {
                if (string.IsNullOrWhiteSpace(assetName)) continue;
                var asset = bundle.LoadAsset<T>(assetName);
                if (asset != null) return asset;
            }
            return null;
        }

        private static bool LoadBundle()
        {
            try
            {
                string dir        = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
                string bundlePath = FindBundlePath(dir, BUNDLE_FILENAME, LEGACY_BUNDLE_FILENAME);

                if (bundlePath == null)
                {
                    Log.LogError($"Bundle not found in {dir} (looked for {BUNDLE_FILENAME} and {LEGACY_BUNDLE_FILENAME}).");
                    // FindBundlePath probes the directory of the EXECUTING assembly, which is
                    // this one. The directory is already printed on the line above; naming the
                    // assembly as well is what makes the two agree.
                    Log.LogError(
                        "Deploy monitortakeover.bundle or monitortakeover.lethalbundle alongside "
                        + "Y4NGZMonitorTakeover.dll, in the directory named above. It is NOT read "
                        + "from Y4NGZCompany's plugin folder any more.");
                    return false;
                }

                // _bundle first. The handle is held for the session, so
                // a second LoadBundle must reuse it — LoadFromFile on an already
                // mounted bundle returns null, and the retry would report a corrupt
                // bundle for a bundle that is loaded and fine.
                // The probe name is the bundled mp4's file name. It only recognises a bundle that is
                // already mounted (the clip itself is not loaded from it), so a rebuilt bundle must
                // keep an asset with that name or this probe must change.
                AssetBundle bundle = _bundle
                    ?? FindPreloadedBundle("y4ngz_monitor_takeover")
                    ?? AssetBundle.LoadFromFile(bundlePath);
                if (bundle == null)
                {
                    Log.LogError("AssetBundle.LoadFromFile returned null (corrupt bundle?).");
                    return false;
                }

                // Diagnostic dump: every asset name in the bundle.
                // Unity sometimes lowercases / path-prefixes asset names.
                // Print them all so the user can confirm the exact strings to
                // pass to LoadAsset<>() for new assets.
                if (CfgVerboseLogging.Value)
                {
                    try
                    {
                        var allNames = bundle.GetAllAssetNames();
                        Log.LogInfo($"[LGUMonitorTakeover] Bundle asset dump: {allNames.Length} entries.");
                        foreach (var n in allNames)
                            Log.LogInfo($"[LGUMonitorTakeover]   asset: {n}");
                    }
                    catch (Exception dumpEx)
                    {
                        Log.LogWarning($"[LGUMonitorTakeover] Bundle asset dump failed: {dumpEx.Message}");
                    }
                }

                // Mumble audio
                var clips = new System.Collections.Generic.List<AudioClip>();
                for (int i = 1; i <= 5; i++)
                {
                    var clip = LoadFirstAsset<AudioClip>(bundle, $"mumble_0{i}");
                    if (clip != null)
                        clips.Add(clip);
                    else
                        Log.LogWarning($"Could not load 'mumble_0{i}' from bundle.");
                }
                MumbleClips = clips.ToArray();

                // The bundle stays mounted; see the _bundle field comment for why
                // unloading it would silence every takeover clip. The preload below
                // forces the FSB payload resident now, so a clip that genuinely
                // cannot decode says so once at load rather than as a wall of Unity
                // errors in the middle of the takeover.
                _bundle = bundle;
                PreloadBundledAudio();
                Log.LogInfo("Bundle loaded successfully (kept mounted so streamed audio clips stay readable).");
                return true;
            }
            catch (Exception ex)
            {
                Log.LogError($"Exception loading bundle: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Forces every bundled takeover clip's sample data resident at load.
        ///
        /// <para><see cref="AudioClip.LoadAudioData"/> pulls the FSB payload through
        /// the still-mounted bundle archive. For the clips authored as
        /// DecompressOnLoad or CompressedInMemory that is all they will ever need
        /// from the archive again; for a Streaming clip the mount itself is what
        /// keeps working, which is why <see cref="_bundle"/> is held either way.</para>
        ///
        /// <para>A failure here is reported, not thrown. The takeover degrades to a
        /// silent one, but the reason lands in the log at
        /// startup — next to the clip's name — instead of arriving as
        /// "Failed reading FSB data" once per playback attempt with nothing in the
        /// message tying it to this mod.</para>
        /// </summary>
        private static void PreloadBundledAudio()
        {
            foreach (AudioClip clip in MumbleClips)
            {
                if (clip == null) continue;
                try
                {
                    // Already resident (or an in-memory clip): nothing to do.
                    if (clip.loadState == AudioDataLoadState.Loaded) continue;
                    if (!clip.LoadAudioData())
                    {
                        Log.LogWarning(
                            $"[LGUMonitorTakeover] Audio clip '{clip.name}' would not preload its sample data from the "
                            + "bundle. It will be silent. This normally means the bundle's .resource companion is "
                            + "missing or truncated - re-deploy monitortakeover.lethalbundle.");
                    }
                }
                catch (Exception ex)
                {
                    Log.LogWarning($"[LGUMonitorTakeover] Preloading audio clip '{clip.name}' failed: {ex.Message}");
                }
            }
        }
    }
}



