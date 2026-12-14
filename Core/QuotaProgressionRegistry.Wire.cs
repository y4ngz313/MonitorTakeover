using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;
using Y4NGZCore.Modules.Quota;
using Y4NGZCompany.ShipSystems.Takeover;

namespace Y4NGZCompany.Core
{
    /// <summary>
    /// The host's soundtrack decision for the current takeover, as it travels on the wire.
    ///
    /// <para>This is deliberately NOT part of <see cref="QuotaTakeoverPayload"/>. It travels as
    /// its own sidecar message: a peer that never registered its handler simply drops it and
    /// keeps the built-in audio bed.</para>
    /// </summary>
    internal readonly struct TakeoverSoundtrackPlanWire
    {
        internal readonly TakeoverSoundtrackMode Mode;
        internal readonly string Source;
        internal readonly string Hash;
        internal readonly float Volume;

        internal TakeoverSoundtrackPlanWire(TakeoverSoundtrackMode mode, string source, string hash, float volume)
        {
            Mode = mode;
            Source = source ?? string.Empty;
            Hash = hash ?? string.Empty;
            Volume = volume;
        }

        internal bool IsOff => Mode == TakeoverSoundtrackMode.Off || string.IsNullOrWhiteSpace(Source);

        /// <summary>
        /// The published "no soundtrack" plan. `default` on a readonly struct skips the
        /// constructor, so its strings are null rather than empty, and `SendSoundtrack` turns a
        /// null <see cref="Hash"/> into a NullReferenceException inside
        /// <c>FixedString128Bytes(string)</c> - on the host, on every quota completion with the
        /// default <c>SoundtrackMode = Off</c>. Every path that means "off" returns this instead.
        /// </summary>
        internal static readonly TakeoverSoundtrackPlanWire Off =
            new TakeoverSoundtrackPlanWire(TakeoverSoundtrackMode.Off, string.Empty, string.Empty, 0f);
    }

    /// <summary>
    /// The host's per-monitor media decision for the current takeover, as it travels on the
    /// wire.
    ///
    /// <para>A sidecar for the same reason <see cref="TakeoverSoundtrackPlanWire"/> is one, and
    /// the pool would not fit the payload's media field cap in any case. A peer that never
    /// registered the handler drops the message and runs the ordinary single-source
    /// takeover.</para>
    ///
    /// <para><see cref="Pool"/> and <see cref="Hashes"/> are index-aligned; a hash is empty for
    /// a YouTube entry, which every peer verifies through its own download of the same
    /// normalized link rather than through the host's bytes.</para>
    /// </summary>
    internal readonly struct TakeoverMediaPlanWire
    {
        internal readonly int Seed;
        internal readonly int MaxPlayers;
        internal readonly string[] Pool;
        internal readonly string[] Hashes;

        internal TakeoverMediaPlanWire(int seed, int maxPlayers, string[] pool, string[] hashes)
        {
            Seed = seed;
            MaxPlayers = maxPlayers;
            Pool = pool ?? Array.Empty<string>();
            Hashes = hashes ?? Array.Empty<string>();
        }

        /// <summary>
        /// True when the host published a pool worth splitting across monitors. One entry is a
        /// published plan that says "everyone on the same source", which is the ordinary
        /// takeover and is handled without any of the extra machinery.
        /// </summary>
        internal bool HasMultipleSources => Pool != null && Pool.Length > 1;
    }

    // A takeover audio file that has been resolved to an absolute path inside
    // the takeover media directory and verified against the host's hash.
    internal readonly struct TakeoverAudioOverrideFile
    {
        internal readonly string Path;
        internal readonly string Hash;
        // Which setting and which published name it came from, for diagnostics only.
        internal readonly string Setting;
        internal readonly string Name;

        internal TakeoverAudioOverrideFile(string setting, string name, string path, string hash)
        {
            Setting = setting ?? string.Empty;
            Name = name ?? string.Empty;
            Path = path ?? string.Empty;
            Hash = hash ?? string.Empty;
        }

        /// <summary>The verified file behind an accepted check; empty for anything else.</summary>
        internal static TakeoverAudioOverrideFile From(TakeoverAudioFileCheck check) =>
            check.Accepted ? new TakeoverAudioOverrideFile(check.Setting, check.Name, check.Path, check.Hash) : default;

        internal bool IsValid => !string.IsNullOrEmpty(Path);
        internal string CacheKey => (Path ?? string.Empty) + "|" + (Hash ?? string.Empty);
        internal string Label => (Setting ?? string.Empty) + " '" + (Name ?? string.Empty) + "'";
    }

    internal static partial class QuotaProgressionRegistry
    {
        // v3 is one length-prefixed blob behind a format byte (QuotaTakeoverPayloadWire)
        // and carries the host's takeover decision, next-period pricing window and quota name. The
        // identifier names v3 so a v2 peer never reads a v3 buffer.
        private const string PayloadMessage = QuotaTakeoverPayloadWire.MessageName;
        private const string GateSnapshotMessage = "Y4NGZCompany.QuotaProgressionSnapshot.v2";
        // Additive by construction: a peer that never registered this handler drops the
        // message and keeps the built-in audio bed (== SoundtrackMode=Off). The takeover payload does
        // not carry it.
        private const string SoundtrackMessage = "Y4NGZCompany.QuotaTakeoverSoundtrack.v1";
        // Same additive construction, same reason: a peer that never registered this
        // handler drops the message and runs the single-source takeover. The
        // takeover payload does not carry it.
        private const string MediaPlanMessage = "Y4NGZCompany.QuotaTakeoverMediaPlan.v1";
        // Additive for the same reason as the two above: the gate snapshot's four fixed
        // strings are frozen, so the moon rules ride their own message. A peer that never
        // registered this handler gates no moons locally; the host still refuses the route.
        private const string MoonRulesMessage = "Y4NGZCompany.QuotaMoonUnlockRules.v1";
        // Never more entries than the cap could ever open decoders for, and a joined length
        // that leaves headroom inside FixedString4096Bytes for the separators.
        private const int MaxPerMonitorPoolEntries = 6;
        private const int MaxPerMonitorPoolChars = 3000;

        // Per-filename cap for every name field. TakeoverAudioPolicy owns the value and
        // rejects an audio name over it before publishing; the send-side truncation below is
        // therefore a no-op for audio and can never turn one file name into another. The joined
        // voice caps keep both index-aligned lists inside their payload fields.
        private const int MaxOverrideFileNameChars = TakeoverAudioPolicy.MaxFileNameChars;
        // A YouTube link travels in the same FixedString512Bytes media field as a
        // filename but is longer than any sane filename; it gets its own cap just
        // under the field's 509-byte capacity instead of the filename cap.
        private const int MaxYoutubeUrlChars = 500;
        private const int MaxMumbleOverrideNameChars = TakeoverAudioPolicy.MaxVoiceNamesChars;
        private const int MaxMumbleOverrideHashChars = TakeoverAudioPolicy.MaxVoiceHashesChars;

        private static readonly NamedMessageRegistration Registration = CreateRegistration();

        // Default is Off, which is exactly what a peer that never received the sidecar
        // message must see, so no "has published" flag is needed.
        private static TakeoverSoundtrackPlanWire _soundtrackPlan = TakeoverSoundtrackPlanWire.Off;
        // Default is an empty pool, which is exactly what a peer that never received the
        // sidecar must see: no per-monitor plan, one shared source.
        private static TakeoverMediaPlanWire _mediaPlan;

        internal static void Tick()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || nm.CustomMessagingManager == null) return;
            string saveName = CurrentSaveName();
            if (!string.Equals(_activeSaveName, saveName, StringComparison.Ordinal))
            {
                _activeSaveName = saveName;
                _hasCurrentPayload = false;
                _soundtrackPlan = TakeoverSoundtrackPlanWire.Off;
                _mediaPlan = default;
                _hasAuthoritativeUpgradeSnapshot = false;
                AuthoritativeUnlockedUpgrades.Clear();
                AuthoritativeConstellationUnlockQuotas.Clear();
                AuthoritativeSuitUnlockQuotas.Clear();
                AuthoritativeStoreItemUnlockQuotas.Clear();
                AuthoritativeMoonUnlockQuotas.Clear();
                _authoritativeQuota = 0;
                _cachedLedger = null;
                _cachedLedgerSave = string.Empty;
                _tokenReplayAttemptsRemaining = 0;
                _ceremonyPointsRaised.Clear();
                _retrying = false;

                // This is where a save change is seen, so it is where the rollover publisher's
                // single-publish latch is cleared for a new save. Without it, save B's quota 1 is
                // suppressed as a duplicate of save A's quota 9 -- the publisher latches the
                // highest count it has seen and has no idea a different save is now loaded. It
                // also discards any objective outcome staged by the previous run.
                QuotaRolloverNotifications.ResetRunState();
            }
            Registration.EnsureRegistered();

            if (nm.IsServer && Time.realtimeSinceStartup >= _nextSnapshotAt)
            {
                _nextSnapshotAt = Time.realtimeSinceStartup + 5f;
                SendGateSnapshot();
                int completed = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
                // Every tick, not only while a reward is owed: the retry never looks past the cap,
                // so quotas above it would otherwise go unpaid without a word.
                if (completed > 0 && _enabled?.Value == true)
                    WarnPastRepeatingCap(completed);
                // Retry only a reward that is owed and payable now. A reward carrying a deferred
                // marker retries with RetryPendingOptionalRewards off; the key only decides
                // whether a reward the pass never tried is tried between rollovers. Before the
                // first completed quota nothing can be owed, so the ledger is not loaded.
                string owed = completed > 0
                    ? QuotaRewardPass.RetryTarget(
                        _enabled?.Value == true, _retryPending?.Value == true, LoadLedger(), CurrentRewardSpecs(),
                        completed, QuotaRewardPayability.Current())
                    : null;
                LogRetryTransition(owed);
                if (owed != null)
                    ApplyRewardsThroughQuota(completed);
            }

            if (nm.IsServer && _tokenReplayAttemptsRemaining > 0 && Time.realtimeSinceStartup >= _nextTokenReplayAt)
            {
                _tokenReplayAttemptsRemaining--;
                _nextTokenReplayAt = Time.realtimeSinceStartup + TokenReplayIntervalSeconds;
                ReplayLedgeredTokenGrants();
            }
        }

        private static NamedMessageRegistration CreateRegistration()
        {
            var registration = new NamedMessageRegistration(
                "Monitor Takeover quota progression",
                new NamedMessageHandler(PayloadMessage, OnPayloadMessage),
                new NamedMessageHandler(GateSnapshotMessage, OnGateSnapshotMessage),
                new NamedMessageHandler(SoundtrackMessage, OnSoundtrackMessage),
                new NamedMessageHandler(MediaPlanMessage, OnMediaPlanMessage),
                new NamedMessageHandler(QuotaStatusWire.MessageName, OnQuotaStatusMessage),
                new NamedMessageHandler(MoonRulesMessage, OnMoonRulesMessage));
            registration.Registered += OnRegistered;
            registration.Unregistering += OnUnregistering;
            return registration;
        }

        /// <summary>
        /// The new-lobby reset. Core raises it in the same call that registered the handlers on
        /// this lobby's messaging manager, before any of them can deliver.
        /// </summary>
        private static void OnRegistered(NetworkManager network)
        {
            ClearQuotaStatus();
            // A new lobby has published nothing yet, and a stale plan from the previous one
            // would silence this lobby's bed under Replace before any takeover ran.
            _soundtrackPlan = TakeoverSoundtrackPlanWire.Off;
            // Nor may it hand this lobby a pool the new host may not even have.
            _mediaPlan = default;
            // Nor may the previous lobby's payload, audio loads, selection or decoded clips
            // carry over: a rejoining client must not prepare or play the last host's files.
            // Needs no live takeover manager.
            _hasCurrentPayload = false;
            TakeoverAudioOverrides.Reset("new lobby");
            try { network.OnClientConnectedCallback += OnClientConnected; }
            catch (Exception ex) { _log?.LogWarning($"Quota progression client-connect hook failed: {ex.Message}"); }
            _nextSnapshotAt = 0f;
            _tokenReplayAttemptsRemaining = 0;
            _ceremonyPointsRaised.Clear();
            _retrying = false;
            if (!network.IsServer) _hasAuthoritativeUpgradeSnapshot = false;
        }

        private static void OnUnregistering(NetworkManager network)
        {
            // NetworkManager.Singleton outlives a lobby; a subscription left on it would fire in the next one.
            if (network != null)
                network.OnClientConnectedCallback -= OnClientConnected;
        }

        /// <summary>
        /// Host-side late-joiner hook. A milestone that already landed in the ledger will never be
        /// re-offered by <see cref="ApplyRewardsThroughQuota"/>, so a player who joins after that
        /// milestone completed would never see its token grant. Schedule a replay pass; the provider
        /// is responsible for de-duplicating per player save.
        ///
        /// <para>First, whether or not progression is on, the joiner gets the takeover
        /// payload every other peer holds, with the host's recorded decision, so its presentation
        /// state matches theirs.</para>
        /// </summary>
        private static void OnClientConnected(ulong clientId)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;
            if (clientId == nm.LocalClientId) return;
            if (_hasCurrentPayload)
            {
                try { SendPayload(_currentPayload, clientId); }
                catch (Exception ex) { _log?.LogWarning($"[QuotaProgression] Sending the takeover payload to client {clientId} failed: {ex.Message}"); }
            }
            if (_enabled?.Value != true) return;

            _tokenReplayAttemptsRemaining = TokenReplayAttempts;
            _nextTokenReplayAt = Time.realtimeSinceStartup + TokenReplayFirstDelaySeconds;
        }

        internal static QuotaTakeoverPayload GetCurrentPayload(string[] builtInDialogue)
        {
            int quota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            // The host never builds a payload without its decision for the quota: with
            // none recorded it decides now. A client's fallback is a local presentation payload
            // (dialogue, media, audio), never stored or sent; it carries no host decision, so it
            // says no takeover, the client's rule for an unknown decision, and a blank quota name.
            EnsureHostDecision(quota);
            QuotaTakeoverPayload payload = _hasCurrentPayload && _currentPayload.Quota == quota
                ? _currentPayload
                : BuildPayload(quota, reportAudio: false, takeoverEnabled: false);
            if (string.IsNullOrWhiteSpace(payload.Dialogue) && builtInDialogue != null && builtInDialogue.Length > 0)
            {
                int index = RandomizeDialogue
                    ? GetRandomizedIndex(builtInDialogue.Length, quota, "built-in")
                    : Math.Max(0, quota - 1) % builtInDialogue.Length;
                payload = payload.WithDialogue(builtInDialogue[index], index);
            }
            return payload;
        }

        /// <summary>
        /// True when this peer holds the host's payload for <paramref name="quota"/>: the host
        /// always, a client once the payload arrived. False means <see cref="GetCurrentPayload"/>
        /// returns this client's own fallback, whose media is its own pick with no host checksum.
        /// </summary>
        internal static bool HoldsHostPayloadFor(int quota) => _hasCurrentPayload && _currentPayload.Quota == quota;

        /// <summary>
        /// The quota name for <paramref name="quota"/>'s reward-screen header: the one in the
        /// payload this peer holds for that quota, which the host built from its own config and a
        /// client received from the host. Empty without such a payload; a client's own config is
        /// never read for it.
        /// </summary>
        internal static string CeremonyName(int quota) =>
            _hasCurrentPayload && _currentPayload.Quota == quota ? _currentPayload.QuotaName : string.Empty;

        internal static void PrepareHostTakeoverPayload(string[] builtInDialogue)
        {
            if (NetworkManager.Singleton?.IsServer != true) return;
            // The re-send carries the decision recorded for this quota (true: the orbit step
            // ensured one before starting), so a late joiner holds the host's decision too, and
            // the host's current pricing window, the value the period-state snapshot sends.
            QuotaTakeoverPayload payload = GetCurrentPayload(builtInDialogue);
            // Every new host takeover re-reads that quota's audio keys and the [Audio] ones from
            // the current config and disk, so a file repaired, replaced or added since the
            // rollover is what plays. Only the audio fields are rebuilt: the dialogue, the media
            // and the selection id the rollover fixed are carried over untouched, and a media file
            // the rollover found no usable copy of is hashed again under the same name.
            BuildAudioOverrideFields(payload.Quota, true,
                out string alarmAudio, out string alarmAudioHash,
                out string mumbleAudio, out string mumbleAudioHashes);
            payload = payload
                .WithAudio(alarmAudio, alarmAudioHash, mumbleAudio, mumbleAudioHashes)
                .WithNextDeadlineDays(QuotaDeadlinePatch.HostActivePricingWindowDays());
            string mediaHash = TakeoverMediaFiles.ChecksumToPublish(MediaDirectory, payload.MediaFile,
                YoutubeVideoResolver.IsYoutubeUrl(payload.MediaFile), payload.MediaHash);
            if (!string.Equals(mediaHash, payload.MediaHash, StringComparison.Ordinal))
                payload = payload.WithMediaHash(mediaHash);
            _currentPayload = payload;
            _hasCurrentPayload = true;
            SendPayload(payload);
            PrepareTakeoverAudio(payload);
            // Re-sent at the head of every BeginTakeover, which is what covers a late joiner:
            // the sidecar has no snapshot of its own.
            SendSoundtrack(BuildSoundtrackPlan());
            // The seed is rolled here too, so the layout is fixed for the takeover that is
            // about to start rather than carried over from the rollover that armed it.
            SendMediaPlan(BuildMediaPlan(payload));
        }

        /// <summary>
        /// Host, at orbit, for a completed quota whose takeover is off — the late-join
        /// re-send <see cref="PrepareHostTakeoverPayload"/> does at a takeover start. Sends the
        /// current payload with the host's current pricing window, so a player who joined since the
        /// rollover holds the same v3 state (the recorded skip and the pricing window) as everyone
        /// else. No audio is prepared and no sidecar is re-sent: no takeover will play them.
        /// </summary>
        internal static void PrepareHostCeremonyPayload()
        {
            if (NetworkManager.Singleton?.IsServer != true) return;
            QuotaTakeoverPayload payload = GetCurrentPayload(null)
                .WithNextDeadlineDays(QuotaDeadlinePatch.HostActivePricingWindowDays());
            _currentPayload = payload;
            _hasCurrentPayload = true;
            SendPayload(payload);
        }

        /// <summary>
        /// Every peer, at BeginTakeover: makes sure the selection this takeover will read
        /// is the one being prepared, and restarts any load that was interrupted. The host and
        /// a client that received the payload were prepared when the selection arrived, so this
        /// re-hashes nothing for them; a client without a host payload prepares its own
        /// fallback here.
        /// </summary>
        internal static void EnsureTakeoverAudioPrepared(string[] builtInDialogue, MonoBehaviour fallbackOwner)
        {
            MonoBehaviour owner = TakeoverAudioOwner();
            if (owner == null) owner = fallbackOwner;
            if (owner == null) return;

            QuotaTakeoverPayload payload = GetCurrentPayload(builtInDialogue);
            if (!TakeoverAudioOverrides.IsPreparedFor(payload))
                TakeoverAudioOverrides.PreparePayload(owner, payload);
            if (!TakeoverAudioOverrides.IsPreparedFor(_soundtrackPlan))
                TakeoverSoundtrack.Prepare(owner, _soundtrackPlan);
            TakeoverAudioOverrides.EnsureRequested(owner);
        }

        /// <summary>
        /// The MonoBehaviour whose GameObject runs audio decodes (on a TakeoverAudioLoader beside
        /// it): this plugin's own persistent host, or the takeover manager when that host is gone
        /// or inactive. Null while the presentation is disabled, so a profile with the takeover
        /// turned off never decodes a file it will never play.
        /// </summary>
        private static MonoBehaviour TakeoverAudioOwner()
        {
            if (!Y4NGZCompany.Bootstrap.TakeoverBootstrap.PresentationActive) return null;
            MonoBehaviour host = MonitorTakeoverPlugin.CoroutineHost;
            if (host != null && host.isActiveAndEnabled) return host;
            TakeoverManager manager = TakeoverManager.Instance;
            return manager != null && manager.isActiveAndEnabled ? manager : null;
        }

        /// <summary>
        /// A takeover's audio starts decoding as soon as this peer knows the selection —
        /// the host when it builds it, a client when the payload arrives — instead of when the
        /// takeover begins.
        /// </summary>
        private static void PrepareTakeoverAudio(QuotaTakeoverPayload payload)
        {
            MonoBehaviour owner = TakeoverAudioOwner();
            if (owner != null) TakeoverAudioOverrides.PreparePayload(owner, payload);
        }

        /// <summary>The soundtrack's local file, prepared like the payload's audio.</summary>
        private static void PrepareTakeoverSoundtrack(TakeoverSoundtrackPlanWire plan)
        {
            MonoBehaviour owner = TakeoverAudioOwner();
            if (owner != null) TakeoverSoundtrack.Prepare(owner, plan);
        }

        // reportAudio: true only where the host publishes its selection (rollover, the debug
        // completion, a new takeover), so the audio diagnostics appear once per preparation and
        // not on every GetCurrentPayload fallback. takeoverEnabled is the caller's: the
        // host's DecideHostTakeover where the payload is published, false for a client's fallback.
        private static QuotaTakeoverPayload BuildPayload(int quota, bool reportAudio, bool takeoverEnabled)
        {
            QuotaMilestoneConfig selected = Milestones.TryGetValue(quota, out QuotaMilestoneConfig exact) && exact.Mode.Value.UsesQuotaDialogueAndMedia() ? exact : null;
            List<QuotaMilestoneConfig> dialoguePool = Milestones.Values
                .Where(item => item.Mode.Value.UsesQuotaDialogueAndMedia() && !string.IsNullOrWhiteSpace(ReadDialogue(item)))
                .OrderBy(item => item.Quota)
                .ToList();
            if (RandomizeDialogue && dialoguePool.Count > 0)
            {
                int index = GetRandomizedIndex(dialoguePool.Count, quota, "configured");
                selected = dialoguePool[index];
            }
            string dialogue = selected != null ? ReadDialogue(selected) : string.Empty;
            string media = PickTakeoverMedia(quota).Source;
            // A YouTube link is resolved by every peer independently, and yt-dlp/FFmpeg
            // output is not byte-stable across machines, so it travels without a hash;
            // each client trusts only its own download of the same normalized link.
            YoutubeVideoResolver.Prefetch(media);
            // The host publishes a file's checksum, empty when it has no usable copy, which every
            // peer then refuses. A client's fallback hashes nothing: it plays its own file by name.
            // Neither reports: the takeover that plays the media does.
            string mediaHash = reportAudio
                ? TakeoverMediaFiles.ChecksumToPublish(MediaDirectory, media, YoutubeVideoResolver.IsYoutubeUrl(media), null)
                : string.Empty;
            // The completed quota's audio keys, never those of the quota RandomizeDialogue picked.
            BuildAudioOverrideFields(quota, reportAudio,
                out string alarmAudio, out string alarmAudioHash,
                out string mumbleAudio, out string mumbleAudioHashes);
            // The next-period deadline days and the quota's Name are the host's, from its own
            // config. A client only builds a payload as a local presentation fallback that is never
            // published or stored, and never reads its own config for them, so it gets 0 and a
            // blank name. The name is stored as clients decode it, so the host's own reward screen
            // and theirs read the same string.
            NetworkManager network = NetworkManager.Singleton;
            bool host = network != null && network.IsServer;
            int nextDeadlineDays = host ? QuotaDeadlinePatch.HostPricingWindowDays(QuotaDeadlineMath.PeriodQuotaAfterRollover(quota)) : 0;
            string quotaName = host && exact != null
                ? QuotaTakeoverPayloadWire.AsSent((exact.Name.Value ?? string.Empty).Trim(), QuotaTakeoverPayloadWire.QuotaNameMaxBytes)
                : string.Empty;
            return new QuotaTakeoverPayload(quota, dialogue, media, mediaHash, selected?.Quota ?? 0,
                alarmAudio, alarmAudioHash, mumbleAudio, mumbleAudioHashes,
                takeoverEnabled, nextDeadlineDays, quotaName);
        }

        // Host-side only: an override is published solely when this machine can
        // resolve and hash the file, so a client never receives a name with an
        // empty hash it would have to trust blindly. TakeoverAudioPolicy decides, and a
        // name too long for its field is rejected rather than truncated into another file.
        // The quota's own AlarmFile and VoiceFiles win over the [Audio] ones when the host can
        // use them (QuotaAudioKeys).
        private static void BuildAudioOverrideFields(int quota, bool report,
            out string alarmAudio, out string alarmAudioHash,
            out string mumbleAudio, out string mumbleAudioHashes)
        {
            string root = MediaDirectory;
            QuotaAudioChoice<TakeoverAudioFileCheck> alarm = QuotaAudioKeys.Pick(
                QuotaAudioKeys.AlarmKey, quota, OwnAudioValue(quota, options => options.AlarmFile.Value), _alarmAudioFile?.Value,
                (setting, value) => TakeoverAudioPolicy.CheckHostFile(root, setting, value), check => check.Accepted);
            alarmAudio = alarm.Check.Accepted ? alarm.Check.Name : string.Empty;
            alarmAudioHash = alarm.Check.Accepted ? alarm.Check.Hash : string.Empty;

            QuotaAudioChoice<TakeoverVoiceSelection> voices = QuotaAudioKeys.Pick(
                QuotaAudioKeys.VoicesKey, quota, OwnAudioValue(quota, options => options.VoiceFiles.Value), _mumbleAudioFiles?.Value,
                (setting, value) => TakeoverAudioPolicy.SelectHostVoices(root, setting, value), selection => selection.Accepted.Count > 0);
            mumbleAudio = voices.Check.Names;
            mumbleAudioHashes = voices.Check.Hashes;

            if (!report) return;
            if (alarm.OwnRejected
                && LogGate.Once("MonitorTakeover.QuotaAudio.ownRejected." + QuotaAudioKeys.QuotaSetting(QuotaAudioKeys.AlarmKey, quota)))
            {
                _log?.LogWarning("[QuotaProgression] " + alarm.OwnCheck.Describe(
                    alarm.Check.Accepted ? "it is not sent to players; the global AlarmFile is used"
                    : alarm.Check.Status == TakeoverAudioFileStatus.Blank
                        ? "it is not sent to players, and the global AlarmFile is blank, so everyone hears the built-in hijack sting"
                        : "it is not sent to players, and the global AlarmFile cannot be used either, so everyone hears the built-in hijack sting"));
            }
            if (!alarm.Check.Accepted && alarm.Check.Status != TakeoverAudioFileStatus.Blank)
                _log?.LogWarning("[QuotaProgression] " + alarm.Check.Describe("it is not sent to players, so everyone hears the built-in hijack sting"));
            if (voices.OwnRejected
                && LogGate.Once("MonitorTakeover.QuotaAudio.ownRejected." + QuotaAudioKeys.QuotaSetting(QuotaAudioKeys.VoicesKey, quota)))
            {
                // Every entry of the quota's own list was rejected; each says so, together, once.
                string ownVoices = QuotaAudioKeys.QuotaSetting(QuotaAudioKeys.VoicesKey, quota);
                string fallback = voices.Check.Accepted.Count > 0
                    ? $"it is not sent to players, and with no usable file in {ownVoices} the global VoiceFiles is used"
                    : voices.Check.Rejected.Count == 0
                        ? $"it is not sent to players, and with no usable file in {ownVoices} and a blank global VoiceFiles everyone hears the built-in voices"
                        : $"it is not sent to players, and with no usable file in {ownVoices} or in the global VoiceFiles everyone hears the built-in voices";
                for (int index = 0; index < voices.OwnCheck.Rejected.Count; index++)
                    _log?.LogWarning("[QuotaProgression] " + voices.OwnCheck.Rejected[index].Describe(fallback));
            }
            for (int index = 0; index < voices.Check.Rejected.Count; index++)
            {
                _log?.LogWarning("[QuotaProgression] " + voices.Check.Rejected[index].Describe(voices.Check.Accepted.Count > 0
                    ? $"it is not sent to players; the other {voices.Check.Accepted.Count} voice file(s) still play"
                    : "it is not sent to players, and with no usable voice file everyone hears the built-in voices"));
            }
            if (alarm.Check.Accepted || voices.Check.Accepted.Count > 0)
            {
                _log?.LogInfo(
                    $"[QuotaProgression] Takeover audio published for quota {quota}: "
                    + $"{(alarm.Check.Accepted ? alarm.Setting + " '" + alarm.Check.Name + "'" : "no AlarmFile (the built-in hijack sting)")}, "
                    + $"{voices.Setting} {voices.Check.Accepted.Count} file(s){(voices.Check.Accepted.Count > 0 ? " '" + voices.Check.Names + "'" : string.Empty)}.");
            }
        }

        // The quota's own value of one audio key, or null when the [Audio] value applies.
        private static string OwnAudioValue(int quota, Func<QuotaMilestoneOptions, string> key)
        {
            bool hasSection = Milestones.TryGetValue(quota, out QuotaMilestoneConfig milestone) && milestone != null;
            return QuotaAudioKeys.OwnValue(hasSection, hasSection ? milestone.Mode.Value : default,
                hasSection ? key(milestone.Options) : null);
        }

        // NGO refuses a ReliableSequenced message larger than one packet, and a long
        // dialogue or voice list can pass that, so a large blob goes fragmented (EmpNet's rule).
        private const int PayloadNonFragmentedLimitBytes = 1024;
        // Above anything the codec can produce from its capped fields; a larger length is corrupt.
        private const int MaxPayloadBlobBytes = 32 * 1024;

        // clientId targets one late joiner; null sends to every peer. Same delivery rule.
        private static void SendPayload(QuotaTakeoverPayload payload, ulong? clientId = null)
        {
            CustomMessagingManager manager = NetworkManager.Singleton?.CustomMessagingManager;
            if (manager == null) return;
            // The per-field character caps apply; the codec adds the byte caps.
            byte[] blob = QuotaTakeoverPayloadWire.Encode(new QuotaTakeoverPayload(
                payload.Quota,
                TruncateFixed(payload.Dialogue, 1000, payload.Quota, "Dialogue"),
                TruncateFixed(payload.MediaFile,
                    YoutubeVideoResolver.IsYoutubeUrl(payload.MediaFile) ? MaxYoutubeUrlChars : MaxOverrideFileNameChars,
                    payload.Quota, "Media"),
                payload.MediaHash,
                payload.SelectionId,
                TruncateFixed(payload.AlarmAudioFile, MaxOverrideFileNameChars, payload.Quota, "AlarmFile"),
                payload.AlarmAudioHash,
                TruncateFixed(payload.MumbleAudioFiles, MaxMumbleOverrideNameChars, payload.Quota, "VoiceFiles"),
                TruncateFixed(payload.MumbleAudioHashes, MaxMumbleOverrideHashChars, payload.Quota, "VoiceFiles checksums"),
                payload.TakeoverEnabled,
                payload.NextDeadlineDays,
                payload.QuotaName));
            int size = sizeof(int) + blob.Length;
            using (var writer = new FastBufferWriter(size, Allocator.Temp))
            {
                writer.WriteValueSafe(blob.Length);
                writer.WriteBytesSafe(blob);
                NetworkDelivery delivery = size <= PayloadNonFragmentedLimitBytes
                    ? NetworkDelivery.ReliableSequenced
                    : NetworkDelivery.ReliableFragmentedSequenced;
                if (clientId.HasValue)
                    manager.SendNamedMessage(PayloadMessage, clientId.Value, writer, delivery);
                else
                    manager.SendNamedMessageToAll(PayloadMessage, writer, delivery);
            }
        }

        private static void OnPayloadMessage(ulong sender, FastBufferReader reader)
        {
            if (sender != NetworkManager.ServerClientId) return;
            if (!TryReadPayloadBlob(reader, out byte[] blob)
                || !QuotaTakeoverPayloadWire.TryDecode(blob, out QuotaTakeoverPayload payload))
            {
                // A truncated or malformed blob is dropped whole; the last good payload stays.
                _log?.LogWarning("[QuotaProgression] Dropped a malformed quota takeover payload from the host.");
                return;
            }
            _currentPayload = payload;
            _hasCurrentPayload = true;
            // Kick off the background download now so a first-time YouTube link has
            // the whole quota cycle to cache before its takeover plays.
            YoutubeVideoResolver.Prefetch(_currentPayload.MediaFile);
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
            {
                // And start verifying and decoding the host's audio selection now, not at
                // BeginTakeover. The host prepared its own copy when it built the payload.
                PrepareTakeoverAudio(_currentPayload);
                // The host's takeover decision for this quota; a client never reads its
                // own config for it, and starts a takeover only on it. Its NextDeadlineDays is
                // informational here: the pricing window reaches clients only through the
                // period-state snapshot (TakeoverRoutePolicy).
                Patches.OnClientTakeoverDecision(payload.Quota, payload.TakeoverEnabled);
            }
        }

        private static bool TryReadPayloadBlob(FastBufferReader reader, out byte[] blob)
        {
            blob = null;
            try
            {
                reader.ReadValueSafe(out int length);
                if (length <= 0 || length > MaxPayloadBlobBytes || length > reader.Length - reader.Position)
                    return false;
                blob = new byte[length];
                reader.ReadBytesSafe(ref blob, length);
                return true;
            }
            catch (Exception)
            {
                blob = null;
                return false;
            }
        }

        // ── Takeover soundtrack sidecar ───────────────────────────────────────

        /// <summary>
        /// The soundtrack plan the current peer should use. Off until the host publishes one,
        /// which is also what an old host that never sends the sidecar leaves in place.
        /// </summary>
        internal static TakeoverSoundtrackPlanWire GetSoundtrackPlan() => _soundtrackPlan;

        /// <summary>The quota of the payload this peer holds; 0 without one.</summary>
        internal static int CurrentPayloadQuota => _hasCurrentPayload ? _currentPayload.Quota : 0;

        /// <summary>
        /// Host-side, for the quota of the current payload: its own Soundtrack wins over the
        /// [Audio] one when the host can use it (QuotaAudioKeys). A local file is published only
        /// when this machine can resolve and hash it, exactly as
        /// <see cref="BuildAudioOverrideFields"/> does for the alarm; a YouTube link is published
        /// in normalized form with no hash, because each peer trusts only its own download of the
        /// same link.
        /// </summary>
        private static TakeoverSoundtrackPlanWire BuildSoundtrackPlan()
        {
            TakeoverSoundtrack.ForgetRefusal();
            TakeoverSoundtrackMode mode = SoundtrackMode;
            int quota = CurrentPayloadQuota;
            if (!QuotaAudioKeys.PickSoundtrack(mode, quota, OwnAudioValue(quota, options => options.Soundtrack.Value),
                    _soundtrackSource?.Value, CheckHostSoundtrack, check => check.Accepted,
                    out QuotaAudioChoice<TakeoverAudioFileCheck> choice))
                return TakeoverSoundtrackPlanWire.Off;

            TakeoverAudioFileCheck source = choice.Check;
            if (choice.OwnRejected
                && LogGate.Once("MonitorTakeover.QuotaAudio.ownRejected." + QuotaAudioKeys.QuotaSetting(QuotaAudioKeys.SoundtrackKey, quota)))
            {
                _log?.LogWarning("[QuotaProgression] " + choice.OwnCheck.Describe(
                    source.Accepted ? "it is not sent to players; the global Soundtrack is used"
                    : source.Status == TakeoverAudioFileStatus.Blank
                        ? "it is not sent to players, and the global Soundtrack is blank, so this takeover plays no soundtrack"
                        : "it is not sent to players, and the global Soundtrack cannot be used either, so this takeover plays no soundtrack"));
            }
            if (!source.Accepted)
            {
                // Recorded, not reported: the takeover that would have played it reports it,
                // under the key it came from ([Quota N] Soundtrack or [Audio] Soundtrack).
                if (source.Status != TakeoverAudioFileStatus.Blank)
                    TakeoverSoundtrack.RecordHostRefusal(source, source.Setting == QuotaAudioKeys.SoundtrackKey
                        ? "[" + MonitorTakeoverConfigSchemaMigration.AudioSection + "] " + source.Setting
                        : source.Setting);
                return TakeoverSoundtrackPlanWire.Off;
            }

            float volume = SoundtrackVolume;
            if (!YoutubeVideoResolver.IsYoutubeUrl(source.Name))
                return new TakeoverSoundtrackPlanWire(mode, source.Name, source.Hash, volume);

            YoutubeVideoResolver.Prefetch(source.Name);
            string normalized = YoutubeVideoResolver.TryNormalizeYoutubeUrl(source.Name, out string url)
                ? url
                : source.Name;
            return new TakeoverSoundtrackPlanWire(
                mode, TruncateFixed(normalized, MaxYoutubeUrlChars, -1, "Soundtrack"), string.Empty, volume);
        }

        // A YouTube link is usable as configured: each peer downloads and trusts only its own
        // copy. A file gets the same host check as AlarmFile and VoiceFiles, so a name too long
        // for the field is rejected, never truncated into the name of some other file.
        private static TakeoverAudioFileCheck CheckHostSoundtrack(string setting, string configured)
        {
            string trimmed = (configured ?? string.Empty).Trim();
            return YoutubeVideoResolver.IsYoutubeUrl(trimmed)
                ? new TakeoverAudioFileCheck(setting, trimmed, TakeoverAudioFileStatus.Accepted, null, null, null)
                : TakeoverAudioPolicy.CheckHostFile(MediaDirectory, setting, trimmed);
        }

        private static void SendSoundtrack(TakeoverSoundtrackPlanWire plan)
        {
            // The host plays from the same struct it publishes, so a host-only failure is
            // reflected on the host's own screen rather than only on the clients'.
            _soundtrackPlan = plan;
            // The host starts decoding a local soundtrack the moment it publishes it.
            PrepareTakeoverSoundtrack(plan);
            CustomMessagingManager manager = NetworkManager.Singleton?.CustomMessagingManager;
            if (manager == null) return;
            using (var writer = new FastBufferWriter(2048, Allocator.Temp))
            {
                writer.WriteValueSafe((int)plan.Mode);
                FixedString512Bytes source = TruncateFixed(plan.Source,
                    YoutubeVideoResolver.IsYoutubeUrl(plan.Source) ? MaxYoutubeUrlChars : MaxOverrideFileNameChars);
                // A null here is a NullReferenceException inside FixedString128Bytes(string),
                // and a plan built with `default` rather than the constructor carries one.
                FixedString128Bytes hash = plan.Hash ?? string.Empty;
                writer.WriteValueSafe(source);
                writer.WriteValueSafe(hash);
                writer.WriteValueSafe(plan.Volume);
                manager.SendNamedMessageToAll(SoundtrackMessage, writer);
            }
        }

        private static void OnSoundtrackMessage(ulong sender, FastBufferReader reader)
        {
            if (sender != NetworkManager.ServerClientId) return;
            reader.ReadValueSafe(out int mode);
            reader.ReadValueSafe(out FixedString512Bytes source);
            reader.ReadValueSafe(out FixedString128Bytes hash);
            reader.ReadValueSafe(out float volume);
            // An unknown mode from a newer host degrades to Off rather than guessing.
            TakeoverSoundtrackMode resolved = mode == (int)TakeoverSoundtrackMode.Replace
                ? TakeoverSoundtrackMode.Replace
                : mode == (int)TakeoverSoundtrackMode.Mix
                    ? TakeoverSoundtrackMode.Mix
                    : TakeoverSoundtrackMode.Off;
            _soundtrackPlan = new TakeoverSoundtrackPlanWire(
                resolved, source.ToString(), hash.ToString(), Mathf.Clamp01(volume));
            // Same reason the media link prefetches here: the whole quota cycle is headroom
            // for a first-time download.
            YoutubeVideoResolver.Prefetch(_soundtrackPlan.Source);
            // A local soundtrack file is verified and decoded from here, like the payload.
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                PrepareTakeoverSoundtrack(_soundtrackPlan);
        }

        // ── Per-monitor media plan sidecar ────────────────────────────────────

        /// <summary>
        /// The per-monitor media plan the current peer should use. An empty pool until the host
        /// publishes one, which is also what an old host that never sends the sidecar leaves in
        /// place — and what a blank <c>MediaPerMonitor</c> publishes.
        /// </summary>
        internal static TakeoverMediaPlanWire GetMediaPlan() => _mediaPlan;

        /// <summary>
        /// Host-side. The pool is published in configured order — the shuffle is the seed's job,
        /// and doing it here would make the wire order the assignment and lose reproducibility.
        /// Only entries this machine can resolve are published, exactly as
        /// <see cref="BuildAudioOverrideFields"/> does: a client is never handed a name the host
        /// itself could not find. A local file travels with its SHA-256; a link travels
        /// normalized and unhashed, because each peer trusts only its own download.
        /// </summary>
        private static TakeoverMediaPlanWire BuildMediaPlan(QuotaTakeoverPayload payload)
        {
            if (!PerMonitorMediaConfigured) return default;

            int seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            int maxPlayers = MaxVideosAtOnce;
            var names = new List<string>();
            var hashes = new List<string>();
            int nameChars = 0;

            foreach (string entry in PerMonitorMediaPool())
            {
                if (names.Count >= MaxPerMonitorPoolEntries)
                {
                    WarnMediaEntryDropped(payload.Quota, "cap", entry,
                        $"MediaPerMonitor lists more than {MaxPerMonitorPoolEntries} entries; '{entry}' and every later entry are ignored, so their monitors keep the default video or static; list at most {MaxPerMonitorPoolEntries}.");
                    break;
                }
                bool isLink = YoutubeVideoResolver.IsYoutubeUrl(entry);
                string published;
                string hash;
                if (isLink)
                {
                    YoutubeVideoResolver.Prefetch(entry);
                    published = TruncateFixed(
                        YoutubeVideoResolver.TryNormalizeYoutubeUrl(entry, out string url) ? url : entry,
                        MaxYoutubeUrlChars, payload.Quota, "MediaPerMonitor entry");
                    hash = string.Empty;
                }
                else
                {
                    published = TruncateFixed(entry, MaxOverrideFileNameChars, payload.Quota, "MediaPerMonitor entry");
                    if (!TryResolveFile(published, TakeoverMediaFiles.Extensions, out string path,
                            out TakeoverAudioFileStatus status, out string locateDetail))
                    {
                        // The size-limit warning in TryResolveFile already names that file.
                        if (status != TakeoverAudioFileStatus.TooLarge)
                            WarnMediaEntryDropped(payload.Quota, "file", entry,
                                new TakeoverAudioFileCheck("MediaPerMonitor", entry, status, null, null, locateDetail)
                                    .Describe("the entry is not published, so its monitor keeps the default video or static"));
                        continue;
                    }
                    hash = TakeoverAudioPolicy.ComputeSha256(path, out string hashError);
                    if (hash.Length == 0)
                    {
                        WarnMediaEntryDropped(payload.Quota, "hash", entry,
                            new TakeoverAudioFileCheck("MediaPerMonitor", entry, TakeoverAudioFileStatus.Unreadable, null, null,
                                string.IsNullOrEmpty(hashError) ? "the checksum came back empty" : hashError)
                                .Describe("the entry is not published, so its monitor keeps the default video or static"));
                        continue;
                    }
                }
                int nextNameChars = nameChars + published.Length + (names.Count > 0 ? 1 : 0);
                if (nextNameChars > MaxPerMonitorPoolChars)
                {
                    WarnMediaEntryDropped(payload.Quota, "chars", entry,
                        $"MediaPerMonitor entries together pass the {MaxPerMonitorPoolChars}-character limit; '{published}' and every later entry are ignored, so their monitors keep the default video or static; shorten the names or links.");
                    break;
                }
                names.Add(published);
                hashes.Add(hash);
                nameChars = nextNameChars;
            }

            // An entirely unresolvable pool still publishes a plan, carrying the one source
            // this takeover would have used anyway; the peer-side resolve turns a one-entry
            // pool into the ordinary single-source takeover on its own.
            if (names.Count == 0)
            {
                string single = payload.MediaFile ?? string.Empty;
                if (single.Length == 0) return new TakeoverMediaPlanWire(seed, maxPlayers, null, null);
                names.Add(TruncateFixed(single,
                    YoutubeVideoResolver.IsYoutubeUrl(single) ? MaxYoutubeUrlChars : MaxOverrideFileNameChars,
                    payload.Quota, "Media"));
                hashes.Add(payload.MediaHash ?? string.Empty);
            }

            return new TakeoverMediaPlanWire(seed, maxPlayers, names.ToArray(), hashes.ToArray());
        }

        private static void SendMediaPlan(TakeoverMediaPlanWire plan)
        {
            // The host runs from the same struct it publishes, so every peer including the host
            // derives its layout from one seed and one pool.
            _mediaPlan = plan;
            CustomMessagingManager manager = NetworkManager.Singleton?.CustomMessagingManager;
            if (manager == null) return;
            using (var writer = new FastBufferWriter(20480, Allocator.Temp))
            {
                writer.WriteValueSafe(plan.Seed);
                writer.WriteValueSafe(plan.MaxPlayers);
                FixedString4096Bytes pool = TruncateFixed(
                    string.Join(";", plan.Pool ?? Array.Empty<string>()), MaxPerMonitorPoolChars);
                FixedString4096Bytes hashes = TruncateFixed(
                    string.Join(";", plan.Hashes ?? Array.Empty<string>()), MaxPerMonitorPoolChars);
                writer.WriteValueSafe(pool);
                writer.WriteValueSafe(hashes);
                manager.SendNamedMessageToAll(MediaPlanMessage, writer);
            }
        }

        private static void OnMediaPlanMessage(ulong sender, FastBufferReader reader)
        {
            if (sender != NetworkManager.ServerClientId) return;
            reader.ReadValueSafe(out int seed);
            reader.ReadValueSafe(out int maxPlayers);
            reader.ReadValueSafe(out FixedString4096Bytes pool);
            reader.ReadValueSafe(out FixedString4096Bytes hashes);
            string[] names = SplitSemicolonList(pool.ToString());
            _mediaPlan = new TakeoverMediaPlanWire(
                seed, Mathf.Clamp(maxPlayers, 1, 6), names, SplitSemicolonListPreservingEmpty(hashes.ToString()));
            // Same headroom argument as the payload's media link: start the downloads now.
            foreach (string entry in names)
                YoutubeVideoResolver.Prefetch(entry);
        }

        private static string TruncateFixed(string value, int maxChars)
        {
            value = value ?? string.Empty;
            return value.Length <= maxChars ? value : value.Substring(0, maxChars);
        }

        // A negative quota names a setting that is not tied to one quota. The warning is built
        // only when the value is actually cut.
        private static string TruncateFixed(string value, int maxChars, int quota, string field)
        {
            value = value ?? string.Empty;
            if (value.Length <= maxChars) return value;
            if (LogGate.Once("MonitorTakeover.Truncate." + quota + "." + field, LogScope.Session))
            {
                _log?.LogWarning(
                    $"[QuotaProgression] {(quota < 0 ? "Takeover" : "Quota " + quota)} {field} is {value.Length} characters, over the {maxChars}-character limit; "
                    + $"the last {value.Length - maxChars} characters are cut before they are sent, so clients never see the entries after the cut "
                    + "(they are not gated or not shown); shorten the setting or split it across quotas.");
            }
            return value.Substring(0, maxChars);
        }

        private static void WarnMediaEntryDropped(int quota, string kind, string entry, string text)
        {
            if (LogGate.Once("MonitorTakeover.Media." + quota + "." + kind + "." + entry, LogScope.Session))
                _log?.LogWarning($"[QuotaProgression] Quota {quota}: {text}");
        }
    }
}
