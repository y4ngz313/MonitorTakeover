// TakeoverManager.cs — Y4NGZ Monitor Takeover
//
// MonoBehaviour that runs the Y4NGZ monitor takeover. This part holds its state and lifecycle;
// the sequence, audio, video, monitor surfaces, HUD and lights, and the red alarm lamps are in
// TakeoverManager.*.cs.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        // ── Singleton ──────────────────────────────────────────────────────────
        internal static TakeoverManager Instance { get; private set; }

        // ── Active flag + coroutine ────────────────────────────────────────────
        private Coroutine _takeoverCoroutine;
        private Coroutine _lightGlowCoroutine;
        private Coroutine _restoreLightsCoroutine;
        private Coroutine _audioFadeCoroutine;
        private bool _takeoverActiveState;
        // Set by OnApplicationQuit, which Unity raises on every live MonoBehaviour before
        // it destroys any. OnDestroy's ForceRestore at quit then owes no ceremony point: the
        // session is ending, not the takeover. MonitorTakeoverHost keeps its own copy of the flag
        // for the same reason (the two can be destroyed in either order).
        private bool _applicationQuitting;

        /// <summary>
        /// A property rather than a field, so the Core monitor-wall lease is taken and
        /// given back at exactly the moments the takeover considers itself running.
        ///
        /// <para>There are four assignments to this in TakeoverSequence and ForceRestore.
        /// Pairing a <c>ClaimWall</c> with each <c>= true</c> and a <c>ReleaseWall</c>
        /// with each <c>= false</c> by hand would be four chances to miss one, and a missed
        /// release is a wall the arbiter reports as owned forever — every later claimant
        /// deferred behind a takeover that ended. The flag is the truth; this is the flag.</para>
        ///
        /// <para>The setter is edge-triggered, so a re-assert of the same value costs nothing
        /// and cannot re-take a lease it already holds.</para>
        /// </summary>
        private bool _takeoverActive
        {
            get => _takeoverActiveState;
            set
            {
                if (_takeoverActiveState == value)
                    return;

                _takeoverActiveState = value;
                if (value)
                {
                    TakeoverMonitorOwnership.ClaimWall("monitor takeover");
                }
                else
                {
                    TakeoverMonitorOwnership.ReleaseWall();
                }
            }
        }
        private string[] _activeDialoguePool;
        private Action _onTakeoverFinished;

        // Raised after a takeover sequence has fully restored the ship and the
        // onFinished callback has run. Never raised from ForceRestore.
        public static event Action OnTakeoverEnded;

        // ── Saved monitor state ───────────────────────────────────────────────
        // Quota/deadline graphics we switched off for the duration of the
        // takeover. This is a list rather than four bools because the graphic
        // that is actually visible on the monitor face is not always the vanilla
        // StartOfRound reference — GeneralImprovements clones the quota/deadline
        // UI onto the physical wall ('ProfitQuotaBG5', 'DeadlineBG6', …), so the
        // visible graphic is a clone. We disable both the vanilla originals and
        // whatever clone is live, then restore each one's state.
        private readonly List<(Behaviour graphic, bool wasEnabled)> _disabledMonitorGraphics
            = new List<(Behaviour, bool)>();
        private bool _levelDescWasEnabled;

        private VideoClip _savedVideoClip;
        private bool _savedVideoLooping;
        private bool _savedVideoPlaying;

        private readonly List<(MeshRenderer renderer, Texture originalTexture)> _overriddenRenderers
            = new List<(MeshRenderer, Texture)>();
        private GeneralImprovementsMonitorLease _generalImprovementsMonitorLease;
        private Coroutine _generalImprovementsLeaseCoroutine;
        private static readonly WaitForSecondsRealtime GiLeaseRefresh = new WaitForSecondsRealtime(0.10f);

        // HDRP/Lit requires writing _BaseColorMap (not _MainTex) for the material
        // to display a texture. Save these originals per renderer so RestoreAll
        // can revert the HDRP-specific properties alongside mainTexture.
        // Per-slot saved state. Cube.001 has multiple material slots (OBC uses
        // index 2 for the body-cam screen, slot 0 is the bottom-left mapScreen,
        // and the frame submesh is yet another slot). mr.material only touches
        // slot 0 — we have to iterate mr.materials to cover them all.
        private readonly Dictionary<MeshRenderer,
            (bool overridden, Texture mainTex, Texture baseColor, Texture unlitColor, Texture emissive, Color emissiveColor, bool hadEmissionKW, bool hadEmissiveMapKW)[]>
            _savedHDRPState = new Dictionary<MeshRenderer,
                (bool, Texture, Texture, Texture, Texture, Color, bool, bool)[]>();

        // Top monitor RawImage overlays (one per Canvas) — kept for fallback
        private readonly List<RawImage> _topMonitorOverlayImages = new List<RawImage>();

        // Bottom-left: the RawImage that displays MapScreenVideo
        private RawImage _videoReelRawImage;
        private Texture  _savedVideoReelTexture;

        // ── Saved HUD state ───────────────────────────────────────────────────
        // We hide CanvasGroups instead of SetActive(false) to avoid triggering the
        // HUDAnimator, which causes the blurry transition on restore.
        // HudSuppressionRegistry owns the alpha/interactable/blocksRaycasts
        // snapshot, refcounted, so the round-end report can suppress the same
        // groups without either side restoring the other's zeroed state as if it
        // were the original.
        private readonly TakeoverHudHold _hudHold = new TakeoverHudHold(group => Destroy(group));

        // Hotbar item-slot GameObjects we deactivated for the takeover. We can't
        // hide the whole hotbar canvas because it's the shared root with the
        // player viewport (would black out the screen). Instead we toggle each
        // individual icon/frame off; activeSelf is restored through the same
        // refcounted registry on cleanup.
        private readonly List<GameObject> _hiddenHotbarObjects = new List<GameObject>();

        // True while HideHUD's claims are live, so a second HideHUD re-asserts them;
        // a live hide must never be re-snapshotted.
        private bool _hudHidden;

        // Bottom-left monitor RT blit target — a coroutine blits our RT into this
        // every frame so whatever game mesh reads MapScreenVideo shows Y4NGZ.
        private RenderTexture _mapScreenRT;
        private Coroutine _mapBlitCoroutine;

        // ── Saved light state ─────────────────────────────────────────────────
        private readonly List<(Light light, float origIntensity, Color origColor)> _savedLights
            = new List<(Light, float, Color)>();

        // ── Saved speaker volume (to suppress orbital PA announcement) ─────────
        private float _savedSpeakerVolume = 1f;
        private bool _speakerVolumeSaved = false;

        // ManualCameraRenderer components disabled during takeover
        private readonly List<(Behaviour component, bool wasEnabled)> _disabledComponents
            = new List<(Behaviour, bool)>();

        // ── Temp runtime objects (destroyed on cleanup) ───────────────────────
        private VideoPlayer _videoPlayer;
        private RenderTexture _renderTexture;
        private string _prePrimedVideoPath;
        // True only while the VideoPlayer is driven by a user-configured
        // source (a loose MP4 or, on the media branch, a cached link). The
        // default video is never "fallen back" from: the watchdog's swap
        // reads this, and the default video has nothing behind it.
        private bool _usingConfiguredVideoSource;
        // HoldForWholeVideo. _mediaLengthPending is true while the
        // sequence is still waiting to learn the configured media's length;
        // _mediaLengthSeconds is the clamped hold once it is known, and stays 0
        // when the length never became available or the watchdog handed the
        // screen to the default video.
        private bool _mediaLengthPending;
        private double _mediaLengthSeconds;
        // Watchdog that swaps a configured source for the default video if it
        // never decodes. It runs alongside the sequence and never blocks it.
        private Coroutine _videoFallbackCoroutine;
        // ── Per-monitor media ────────────────────────────────────────────────
        // Player 0 is _videoPlayer on _renderTexture, which SetupVideo,
        // PrimeVideoForDisplay, AdoptConfiguredMediaLength, the watchdog and
        // its SwapToDefaultVideo, SignalLostStaticLoop, the map blit and
        // RestoreAll read directly. Only the extra players live here, so with
        // the feature off none exists and the primary runs alone.
        private sealed class TakeoverExtraMediaPlayer
        {
            internal int Index;
            internal VideoPlayer Player;
            internal RenderTexture Texture;
            internal Texture2D ImageTexture;
            internal string Source;
            internal Coroutine Watchdog;
            internal Coroutine MirrorLoop;
        }

        /// <summary>One assignable surface the takeover paints, remembered so a per-monitor
        /// plan can repaint it with a different player's texture after the discovery passes
        /// have run. Collected only while a plan is active.</summary>
        private readonly struct TakeoverMediaPaintSite
        {
            internal readonly TakeoverMediaSurfaceKey Key;
            internal readonly Material Material;
            internal readonly RawImage Overlay;

            internal TakeoverMediaPaintSite(TakeoverMediaSurfaceKey key, Material material, RawImage overlay)
            {
                Key = key;
                Material = material;
                Overlay = overlay;
            }
        }

        private readonly List<TakeoverExtraMediaPlayer> _extraMediaPlayers =
            new List<TakeoverExtraMediaPlayer>();
        private readonly List<TakeoverMediaPaintSite> _mediaPaintSites =
            new List<TakeoverMediaPaintSite>();
        private TakeoverMediaPlan _mediaPlan;
        // How many GI binding slots BuildGiSurfaceTextures fills. The lease binds the map plus
        // every API screen it finds, which on a stock GI wall is well under this; the surplus
        // entries are ignored by ApplyAll, and a wall larger than this simply falls back to the
        // primary for its tail bindings.
        private const int GiSurfaceTextureSlots = 32;

        /// <summary>Players actually open, primary included. Never larger than the cap.</summary>
        private int ActiveMediaPlayerCount => _extraMediaPlayers.Count + 1;

        private AudioSource _mumbleSource;
        private AudioSource _alarmSource;
        private AudioSource _droneSource;
        // The voice loop, so a Replace that fails after the voices were due can start it once
        // and never twice.
        private Coroutine _mumbleCoroutine;
        private GameObject _dialogueCanvasGO;
        private Texture2D _customImageTexture;
        private bool _useQuotaProgressionPayload;
        // The takeover's one audio decision (configured alarm, voices, local soundtrack),
        // captured at the shared preparation deadline. Its clips are pinned until RestoreAll.
        private TakeoverAudioSnapshot _audio = TakeoverAudioSnapshot.Empty;
        // True from the audio decision until the CRT transition or a restore. Nothing may
        // start, restart or recover a bed layer outside it, which is what keeps a late player
        // error from reviving audio after ForceRestore.
        private bool _audioBedOpen;
        // The ongoing bed layers a Replace soundtrack suppressed when they came due. A
        // Replace that fails afterwards starts exactly these, once. The whine and the alarm are
        // deliberately not tracked: they are the takeover's opening, and a late one is a fault.
        private bool _droneSuppressed;
        private bool _mumbleSuppressed;
        // Takeover soundtrack. The plan is resolved once at the head of TakeoverSequence
        // and is only ever non-None when _useQuotaProgressionPayload is true.
        private TakeoverSoundtrackPlan _soundtrackPlan;
        // A plan is not playback. True once the source is confirmed: a local clip
        // playing, or a VideoPlayer prepared with an enabled audio track routed to our source.
        private bool _soundtrackConfirmed;
        private float _soundtrackStartedAt;
        private AudioSource _soundtrackSource;
        // Only for TakeoverSoundtrackKind.YoutubeCached: a second, hidden VideoPlayer whose
        // picture goes nowhere and whose audio track is the soundtrack. Unity has no
        // audio-only decoder for the AAC in the resolver's mp4, which is why this exists.
        private VideoPlayer _soundtrackPlayer;
        private RenderTexture _soundtrackDummyRT;
        private Coroutine _soundtrackCoroutine;
        private static readonly WaitForSeconds SoundtrackStartupPoll = new WaitForSeconds(0.25f);
        private static readonly WaitForSeconds SoundtrackPlayingPoll = new WaitForSeconds(0.5f);

        /// <summary>
        /// True while Replace is in force and the soundtrack has not failed: from the plan
        /// until playback is confirmed (so the bed is never heard and then cut), and for as long
        /// as it then plays. <see cref="FailSoundtrack"/> drops the plan, which ends this.
        /// </summary>
        private bool SoundtrackSilencesBed => _soundtrackPlan.Silences;

        // ── Dialogue pool ─────────────────────────────────────────────────────
        private static readonly string[] DialoguePool =
        {
            "First satisfactory output from this crew.\nClean execution. I had the over on you\nfinishing this one alive, paid out nicely.\nReinvesting immediately. I want you to know\nI don't celebrate. Celebration implies surprise.\nI'm not surprised. I'm confirmed.",
            "Consistent output. I respect the margins\non this run. Reminds me of when I wrote\nTech Talk — calculated, efficient, no wasted\nbars. Every word in that track had a function.\nEvery syllable was load-bearing. That's what\nI need from you. Load-bearing performance.\nNo filler. No ad-libs. Just execution.",
            "You're demonstrating real value. I moved\nsome numbers around on the back end,\nnothing you need to worry about. Just keep\nperforming. I restructured some of the internal\nmetrics to better reflect what I'm seeing out\nthere. Again, not your concern. Your concern\nis scrap. My concern is everything else.",
            "I was in New York closing something.\nCan't say what. Point is, I had action on\nfour different outcomes this week and every\nsingle one hit. You were one of them.\nCongratulations. I sat in a steakhouse in\nMurray Hill afterward and ate alone. Not\nbecause I had to. Because the booth across\nfrom me was occupied by a version of me\nwho didn't need to eat. We didn't speak.",
            "I want you to understand something.\nJuice WRLD recorded hundreds of songs that\nnever came out. Hundreds. That's not waste.\nThat's pipeline. You are pipeline. Keep moving.\nPeople called him prolific. I call him\noperationally sound. He understood throughput.\nMost artists don't. Most crews don't either.",
            "I've been running the numbers on crew\nsurvivability and I'll be honest, you're\noutperforming the model. I don't like when\nthings outperform the model. It means the\nmodel is wrong. I'll adjust. I've already\nstarted recalibrating. By tomorrow morning\nthe model will expect exactly what you\ndelivered today. You'll have to do better.\nThat's not a threat. That's forecasting.",
            "Wrote Bruises about a very specific feeling.\nNot pain exactly. More like the moment you\nrealize pain is just overhead. You account\nfor it. You build it into the forecast.\nQuota's done. People thought that song was\nabout a relationship. It was about depreciation.\nPhysical, emotional, structural. Everything\nbruises. The question is whether you write\nit off or capitalize it.",
            "I placed a parlay — crew survival, scrap\ntotal, and whether anyone would cry on the\nship. Two out of three hit. I won't say which\none missed. The book I use doesn't ask\nquestions. I like that about them. They\nunderstand that a bet is just a belief with\ncollateral. I believe in very specific things.\nYou should find that comforting.",
            "Took a red-eye to New York. Sat in a booth\nat a restaurant in Midtown for four hours.\nDidn't order anything. Waitress asked if I was\nokay. I said 'Yeah what.' She didn't ask again.\nGood trip overall. Flew back the same night.\nDidn't sleep. Wrote half a verse on the plane\nabout lunar rotation cycles. Scrapped it.\nToo honest.",
            "I'm going to be transparent with you\nbecause I think you've earned it. Magic Trik\nisn't about magic. It's about making people\nlook where you want them to look. That's all\nmanagement is. Misdirection with benefits.\nI learned that in New York. I learned it again\non Titan. Some lessons you have to learn in\ntwo places before they stick.",
            "I have a spreadsheet. You're on it.\nEveryone's on it. The columns are labeled\nbut I won't share what the labels mean.\nYour column is trending upward. Be grateful\nfor that. I update it manually. Not because\nI have to. The automation works fine. I just\nlike the feeling of typing the numbers myself.\nIt keeps me connected to the data. The data\nkeeps me connected to you.",
            "Juice never made it this far. Different\ncontext. But I think about it. I think about\nwhat it means to keep going past the point\nwhere someone else stopped. Not better.\nJust still here. Still filing. Still submitting.\nThere's a version of Rockstar Status I never\nreleased where the second verse is just me\nreading quarterly projections over an 808.\nIt goes harder than you'd think.",
            "I shorted three crews this cycle. Not yours.\nYours I'm long on. That's not loyalty.\nThat's positioning. Rockstar Status was about\npositioning. Nobody understood that. They\nheard the hook and thought it was about fame.\nIt was about leverage. Every bar in that song\nis a hedge against irrelevance. I don't write\nmusic. I write instruments. Financial ones.",
            "I stood in the ship hallway for forty-five\nminutes this morning. Not thinking. Not\nwaiting. Just auditing. Internally. Everything\nchecks out. Everything always checks out.\nThat's what concerns me. When the numbers\nare too clean it means something isn't being\nmeasured. I've started measuring things that\ndon't have units yet. I'll name the units later.\nOne of them might be named after you.",
            "Someone asked me what Y4NGZ stands for.\nI told them it doesn't stand for anything.\nThey said everything has to mean something.\nI fired them. Not from a job. Just in general.\nFrom everything. They still exist but in a\nreduced capacity. I think about that interaction\nwhen I'm trying to fall asleep. Not because\nit bothers me. Because it's the only thing\nthat's quiet enough.",
            "The line on the next quota is steep but\nI've seen your work and frankly the house\nis wrong. The house is always wrong.\nI am the house. I am wrong. This is fine.\nI built the odds myself. Used a model I wrote\non a napkin in JFK. The napkin is framed in\nmy studio now. It's the most important thing\nI've ever written and it's just numbers.",
            "New York again. Times Square. I looked up\nat one of those billboards and for a second\nit said something meant only for me. Then it\nwent back to normal. I placed a bet on whether\nit would happen again. It did. I'm up on the\nyear. I'm up on the lifetime. The problem is\nI don't know what I'm winning. The money goes\nsomewhere. I go somewhere. We never end up\nin the same place.",
            "I don't have anything to say right now.\nBut I'm choosing to be here. That's worse\nand I need you to understand that. Silence\nfrom me isn't empty. It's full. It's a room\nwith no furniture that still feels crowded.\nThat's what the next album sounds like.\nYou'll never hear it.",
            "The next song is called Margin Call.\nIt's three minutes of silence over an 808.\nThe silence is the point. The 808 is for the\nshareholders. I played it for someone once\nand they left the room. Not because it was\nbad. Because they understood it. Understanding\nis the most violent thing you can do to\na person.",
            "I ran the numbers on your life expectancy.\nBet the under. Nothing personal. Everything\npersonal. Quota's done. I have a policy of\nnever apologizing for a position I've taken.\nThe position is the apology. The odds are the\nexplanation. If you survive long enough I'll\nclose the bet at a loss and I will feel nothing\nabout it. That's not cold. That's solvent.",
            "Every moon is New York if you think about\nit long enough. I have thought about it long\nenough. The same grid. The same strangers.\nThe same feeling that you're being watched\nby something that doesn't care about you\nspecifically but cares about what you represent\nstatistically. I wrote a hook about it.\nIt goes hard. You'll never hear it.",
        };

        // ─────────────────────────────────────────────────────────────────────
        // Lifecycle
        // ─────────────────────────────────────────────────────────────────────

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            CRTStatic.EnsurePrePrimed();
        }

        private void Update()
        {
            _hudHold.Pump();
        }

        // Unity evaluates the ship animator between Update and LateUpdate, so the lamp write here is the
        // one this frame renders.
        private void LateUpdate()
        {
            UpdateAlarmLamps(managerDestroyed: false);
        }

        private void OnApplicationQuit()
        {
            _applicationQuitting = true;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                ForceRestore("OnDestroy");
                // No LateUpdate follows, so lit red lamps end here.
                UpdateAlarmLamps(managerDestroyed: true);
                _hudHold.DestroyAllNow(teardown: true);
                // A lease can outlive the takeover: release unconditionally so a
                // destroyed manager never leaves the arbiter reporting a dead owner.
                TakeoverMonitorOwnership.ReleaseWall();
                Instance = null;
            }
        }

        internal static void EnsureInstance()
        {
            if (Instance != null) return;
            var go = new GameObject("Y4NGZ_TakeoverManager");
            go.AddComponent<TakeoverManager>();
        }

        internal static bool IsActive => Instance != null && Instance._takeoverActive;

        // A takeover step's swallowed failure: one Warning per round and step with its effect,
        // and the exception itself at Debug.
        private static void WarnFailedOnce(string step, string effect, Exception ex)
        {
            if (!LogGate.Once("MonitorTakeover.Failed." + step)) return;
            TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] {step} failed; {effect}.");
            TakeoverBootstrap.Log.LogDebug($"[TakeoverManager] {step} failed: {ex}");
        }

        // Short courtesy wait after pre-priming + entry static if a cold custom
        // video is still finishing its first frame.
        private const float VideoPrimeGraceSeconds = 0.25f;

        // How long a user-configured source gets to decode before the default
        // video takes the screen. This runs in the background — it is not, and
        // must not become, a gate on the sequence.
        private const float ConfiguredVideoFallbackSeconds = 4f;

        // Longest a HoldForWholeVideo hold waits for the configured
        // source to prepare before giving up and leaving the configured
        // Takeover Duration in place. Generous because a cached link is read
        // off disk by the same decoder that PrimeVideoForDisplay stopped
        // waiting on after one second, and short against the 30-minute clamp.
        private const float MediaLengthPrepareGraceSeconds = 30f;

        // Upper bound on a media-length hold: 30 minutes.
        private const float MediaLengthMaxSeconds = 1800f;

        // How long the whole decode gets before the monitors are given visible
        // content that does not depend on a decoder at all.
        private const float SignalLostAfterSeconds = 6f;

        // Spacing of the Prepare() re-issues. A player that silently declined
        // the first request usually declines every one of them — but re-issuing
        // is nearly free, and it is the only thing that rescues the genuine
        // "asked before the carrier was ready" case.
        private const float PrepareRetrySeconds = 2f;

        // ── "Signal lost" static fallback ─────────────────────────────────────
        //
        // The takeover's whole premise is that something has seized the ship's
        // monitors. A wall of black reads as a broken mod; a wall of CRT snow
        // reads as the seizure it is meant to be, and it keeps the dialogue,
        // the alarm and the lighting sequence coherent even when no frame is
        // ever decoded. It writes into the SAME RenderTexture everything else
        // is already bound to, so every surface — vanilla materials, the
        // MapScreenVideo blit and GI's property-block lease — picks it up with
        // no rebinding.
        private Coroutine _signalLostCoroutine;
    }
}
