using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Video;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core;
using Y4NGZCompany.Core.Compat;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        /// <summary>
        /// Resolves the ship monitor bank's world position so the broadcast-hijack sting, 55 Hz
        /// CRT hum, and static snow bursts spatialize from the monitors themselves (#2226 D1).
        /// </summary>
        private static Vector3 ResolveMonitorBankPosition()
        {
            GameObject cube001 = MonitorWallLookup.FindScreenObject(MonitorWallScreen.Cube001);
            if (cube001 != null) return cube001.transform.position;

            GameObject wall = MonitorWallLookup.FindWallRoot();
            if (wall != null) return wall.transform.position;

            StartOfRound sor = StartOfRound.Instance;
            if (sor != null)
            {
                if (sor.elevatorTransform != null)
                {
                    Transform shipWall = sor.elevatorTransform.Find(MonitorWallLookup.WallShipPath);
                    if (shipWall != null) return shipWall.position;
                }
                if (sor.shipAnimator != null)
                {
                    Transform animWall = sor.shipAnimator.transform.Find(MonitorWallLookup.WallShipPath);
                    if (animWall != null) return animWall.position;
                }
                if (sor.mapScreen != null && sor.mapScreen.mesh != null)
                    return sor.mapScreen.mesh.transform.position;
                if (sor.speakerAudioSource != null)
                    return sor.speakerAudioSource.transform.position;
                return sor.transform.position;
            }

            return Vector3.zero;
        }

        private static void ConfigureSpatialMonitorBankAudio(
            AudioSource source,
            Vector3 monitorBankPosition,
            float volume,
            bool loop)
        {
            source.transform.position = monitorBankPosition;
            source.spatialBlend = TakeoverHijackSynthesis.SpatialBlend;
            source.minDistance = TakeoverHijackSynthesis.SpatialMinDistance;
            source.maxDistance = TakeoverHijackSynthesis.SpatialMaxDistance;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.dopplerLevel = 0f;
            source.playOnAwake = false;
            source.volume = volume;
            source.loop = loop;
        }

        // Opening takeover sting / configured AlarmFile override (#2226 D1, revising #1955 D27):
        // Never plays or loops StartOfRound.alarmSFX. By default plays the pre-synthesized one-shot
        // procedural broadcast-hijack sting spatialized (0.75 blend) at the ship monitor bank; when
        // a player explicitly configures AlarmFile, plays that verified override clip instead.
        private void PlayAlarm()
        {
            if (SoundtrackSilencesBed) return;

            AudioClip clip;
            bool loop;
            float volume;
            if (_useQuotaProgressionPayload && _audio.Alarm != null)
            {
                clip = _audio.Alarm;
                loop = true;
                volume = 0.8f;
                TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] Alarm source: {clip.name} (from AlarmFile)");
            }
            else
            {
                clip = CRTStatic.GetHijackStingClip();
                loop = false;
                volume = TakeoverHijackSynthesis.HijackStingVolume;
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] Alarm source: {clip.name} (from built-in broadcast-hijack sting)");
            }

            if (clip == null) return;

            var alarmGO = new GameObject("Y4NGZ_Alarm");
            DontDestroyOnLoad(alarmGO);
            _alarmSource = alarmGO.AddComponent<AudioSource>();
            if (_alarmSource == null)
            {
                Destroy(alarmGO);
                return;
            }

            ConfigureSpatialMonitorBankAudio(_alarmSource, ResolveMonitorBankPosition(), volume, loop);
            _alarmSource.clip = clip;
            _alarmSource.Play();
        }

        // Subtle 55 Hz CRT hum loop anchored at the ship monitor bank (spatialBlend = 0.75f).
        // Uses the pre-synthesized 2.0 s seamless loop clip so t=0 incurs 0 ms sample synthesis.
        private void StartDrone()
        {
            if (SoundtrackSilencesBed)
            {
                _droneSuppressed = true;
                return;
            }

            AudioClip clip = CRTStatic.GetCrtHumClip();
            if (clip == null) return;

            var droneGO = new GameObject("Y4NGZ_Drone");
            DontDestroyOnLoad(droneGO);
            _droneSource = droneGO.AddComponent<AudioSource>();
            if (_droneSource == null)
            {
                TakeoverBootstrap.Log.LogWarning("[TakeoverManager] StartDrone: AddComponent<AudioSource> returned null.");
                Destroy(droneGO);
                return;
            }

            ConfigureSpatialMonitorBankAudio(
                _droneSource,
                ResolveMonitorBankPosition(),
                TakeoverHijackSynthesis.CrtHumVolume,
                loop: true);
            _droneSource.clip = clip;
            _droneSource.Play();
            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] StartDrone: looping '{clip.name}' len={clip.length:F2}s " +
                $"spatial={_droneSource.spatialBlend:F2} vol={_droneSource.volume:F2} isPlaying={_droneSource.isPlaying}");
        }

        // Smooth 0.35 s volume fade-out across all active takeover audio sources on natural exit.
        private IEnumerator FadeOutTakeoverAudio(float fadeDurationSeconds)
        {
            if (_mumbleCoroutine != null) { StopCoroutine(_mumbleCoroutine); _mumbleCoroutine = null; }
            if (_soundtrackCoroutine != null) { StopCoroutine(_soundtrackCoroutine); _soundtrackCoroutine = null; }

            float startDroneVol = _droneSource != null ? _droneSource.volume : 0f;
            float startMumbleVol = _mumbleSource != null ? _mumbleSource.volume : 0f;
            float startAlarmVol = _alarmSource != null ? _alarmSource.volume : 0f;
            float startSoundtrackVol = _soundtrackSource != null ? _soundtrackSource.volume : 0f;

            float elapsed = 0f;
            while (elapsed < fadeDurationSeconds)
            {
                elapsed += Time.deltaTime;
                float gain = TakeoverHijackSynthesis.EvaluateExitFadeGain(elapsed, fadeDurationSeconds);
                if (_droneSource != null) _droneSource.volume = startDroneVol * gain;
                if (_mumbleSource != null) _mumbleSource.volume = startMumbleVol * gain;
                if (_alarmSource != null) _alarmSource.volume = startAlarmVol * gain;
                if (_soundtrackSource != null) _soundtrackSource.volume = startSoundtrackVol * gain;
                yield return null;
            }

            if (_droneSource != null) { _droneSource.volume = 0f; _droneSource.Stop(); }
            if (_mumbleSource != null) { _mumbleSource.volume = 0f; _mumbleSource.Stop(); }
            if (_alarmSource != null) { _alarmSource.volume = 0f; _alarmSource.Stop(); }
            StopSoundtrack("CRT exit fade");
            _audioFadeCoroutine = null;
        }

        // ── Takeover soundtrack ───────────────────────────────────────────────

        private void StartSoundtrack()
        {
            _soundtrackStartedAt = Time.time;
            switch (_soundtrackPlan.Kind)
            {
                case TakeoverSoundtrackKind.None:
                    return;

                case TakeoverSoundtrackKind.LocalClip:
                {
                    AudioClip clip = _soundtrackPlan.Clip;
                    if (clip == null)
                    {
                        FailSoundtrack("its decoded clip was destroyed before it could start");
                        return;
                    }
                    AudioSource source = EnsureSoundtrackSource();
                    if (source == null)
                    {
                        FailSoundtrack("no audio source could be created for it");
                        return;
                    }
                    source.clip = clip;
                    source.loop = true;
                    source.Play();
                    if (!source.isPlaying)
                    {
                        FailSoundtrack($"'{clip.name}' did not start playing");
                        return;
                    }
                    _soundtrackConfirmed = true;
                    TakeoverBootstrap.Log.LogInfo(
                        $"[TakeoverManager] StartSoundtrack: playing '{clip.name}' ({clip.length:F2}s) "
                        + $"mode={_soundtrackPlan.Mode} vol={_soundtrackPlan.Volume:F2}.");
                    _soundtrackCoroutine = StartCoroutine(WatchSoundtrack());
                    return;
                }

                case TakeoverSoundtrackKind.ReuseVideoTrack:
                {
                    if (!_usingConfiguredVideoSource)
                    {
                        FailSoundtrack("the takeover video it shares is not playing, so there is no track to reuse");
                        return;
                    }
                    TakeoverBootstrap.Log.LogInfo(
                        $"[TakeoverManager] StartSoundtrack: reusing the takeover video's own audio track "
                        + $"(mode={_soundtrackPlan.Mode} vol={_soundtrackPlan.Volume:F2}); waiting for it to prepare.");
                    _soundtrackCoroutine = StartCoroutine(WatchSoundtrack());
                    return;
                }

                case TakeoverSoundtrackKind.YoutubeCached:
                {
                    AudioSource source = EnsureSoundtrackSource();
                    if (source == null)
                    {
                        FailSoundtrack("no audio source could be created for it");
                        return;
                    }
                    try
                    {
                        _soundtrackDummyRT = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32);
                        _soundtrackDummyRT.Create();

                        _soundtrackPlayer = gameObject.AddComponent<VideoPlayer>();
                        _soundtrackPlayer.playOnAwake = false;
                        _soundtrackPlayer.source = VideoSource.Url;
                        _soundtrackPlayer.url = new Uri(_soundtrackPlan.ResolvedPath).AbsoluteUri;
                        _soundtrackPlayer.renderMode = VideoRenderMode.RenderTexture;
                        _soundtrackPlayer.targetTexture = _soundtrackDummyRT;
                        _soundtrackPlayer.isLooping = true;
                        _soundtrackPlayer.skipOnDrop = true;
                        _soundtrackPlayer.waitForFirstFrame = false;
                        _soundtrackPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
                        _soundtrackPlayer.controlledAudioTrackCount = 1;
                        _soundtrackPlayer.EnableAudioTrack(0, true);
                        _soundtrackPlayer.SetTargetAudioSource(0, source);
                        _soundtrackPlayer.errorReceived -= OnSoundtrackErrorReceived;
                        _soundtrackPlayer.errorReceived += OnSoundtrackErrorReceived;
                        _soundtrackPlayer.Prepare();
                        _soundtrackPlayer.Play();
                        TakeoverBootstrap.Log.LogInfo(
                            $"[TakeoverManager] StartSoundtrack: driving the cached soundtrack video's audio track "
                            + $"(mode={_soundtrackPlan.Mode} vol={_soundtrackPlan.Volume:F2}); waiting for it to prepare.");
                    }
                    catch (Exception ex)
                    {
                        FailSoundtrack($"the hidden soundtrack player failed to start ({ex.GetType().Name}: {ex.Message})");
                        return;
                    }
                    _soundtrackCoroutine = StartCoroutine(WatchSoundtrack());
                    return;
                }
            }
        }

        private IEnumerator WatchSoundtrack()
        {
            while (_takeoverActive && _audioBedOpen && _soundtrackPlan.Active)
            {
                if (!_soundtrackConfirmed)
                {
                    string failure = CheckSoundtrackStartup(out bool confirmed);
                    if (failure != null)
                    {
                        FailSoundtrack(failure);
                        yield break;
                    }
                    if (confirmed)
                    {
                        _soundtrackConfirmed = true;
                        TakeoverBootstrap.Log.LogInfo(
                            $"[TakeoverManager] Soundtrack confirmed after {Time.time - _soundtrackStartedAt:F1}s: "
                            + $"the {(_soundtrackPlan.Kind == TakeoverSoundtrackKind.ReuseVideoTrack ? "takeover video's" : "cached soundtrack video's")} "
                            + "audio track is prepared and routed.");
                    }
                    else if (Time.time - _soundtrackStartedAt >= Y4NGZCompany.Core.TakeoverAudioPolicy.SoundtrackStartupSeconds)
                    {
                        FailSoundtrack(
                            $"its video did not prepare an audio track within {Y4NGZCompany.Core.TakeoverAudioPolicy.SoundtrackStartupSeconds:F0}s");
                        yield break;
                    }
                    yield return SoundtrackStartupPoll;
                    continue;
                }

                if (_soundtrackPlan.Kind == TakeoverSoundtrackKind.LocalClip
                    && _soundtrackSource != null
                    && !_soundtrackSource.isPlaying)
                {
                    _soundtrackSource.Play();
                    if (!_soundtrackSource.isPlaying)
                    {
                        FailSoundtrack("the local soundtrack stopped and would not restart");
                        yield break;
                    }
                }
                yield return SoundtrackPlayingPoll;
            }
        }

        private string CheckSoundtrackStartup(out bool confirmed)
        {
            confirmed = false;
            switch (_soundtrackPlan.Kind)
            {
                case TakeoverSoundtrackKind.LocalClip:
                    if (_soundtrackSource == null) return "its audio source is gone";
                    confirmed = _soundtrackSource.isPlaying;
                    return null;
                case TakeoverSoundtrackKind.YoutubeCached:
                    return CheckSoundtrackPlayer(_soundtrackPlayer, out confirmed);
                case TakeoverSoundtrackKind.ReuseVideoTrack:
                    if (!_usingConfiguredVideoSource)
                        return "the takeover video it shares fell back to the default video";
                    return CheckSoundtrackPlayer(_videoPlayer, out confirmed);
                default:
                    return null;
            }
        }

        private string CheckSoundtrackPlayer(VideoPlayer player, out bool confirmed)
        {
            confirmed = false;
            if (player == null) return "its video player is gone";
            if (!player.isPrepared) return null;
            if (player.audioTrackCount == 0) return "its video has no audio track";
            if (!player.IsAudioTrackEnabled(0)) return "its video's audio track is disabled";
            if (player.audioOutputMode != VideoAudioOutputMode.AudioSource
                || _soundtrackSource == null
                || player.GetTargetAudioSource(0) != _soundtrackSource)
                return "its video's audio is not routed to the soundtrack";
            confirmed = true;
            return null;
        }

        private void FailSoundtrack(string reason)
        {
            if (!_soundtrackPlan.Active) return;
            bool wasReplacing = _soundtrackPlan.Silences;
            TakeoverBootstrap.Log.LogWarning(
                $"[TakeoverManager] Soundtrack failed: {reason}. "
                + (wasReplacing
                    ? "Leaving Replace: the drone and voice lines play for the rest of this takeover."
                    : "The takeover audio continues without it."));

            StopSoundtrack(null);
            if (_soundtrackSource != null) _soundtrackSource.mute = true;
            DisposeSoundtrackPlayer();
            _soundtrackPlan = default;
            _soundtrackConfirmed = false;

            if (!_takeoverActive || !_audioBedOpen) return;
            if (_droneSuppressed)
            {
                _droneSuppressed = false;
                if (_droneSource == null) StartDrone();
            }
            if (_mumbleSuppressed)
            {
                _mumbleSuppressed = false;
                StartMumble();
            }
        }

        private void StopSoundtrack(string reason)
        {
            if (_soundtrackCoroutine != null) { StopCoroutine(_soundtrackCoroutine); _soundtrackCoroutine = null; }
            if (_soundtrackPlayer != null) { try { _soundtrackPlayer.Stop(); } catch { /* harmless: FailSoundtrack disposes it, RestoreAll destroys it */ } }
            if (_soundtrackSource != null) { try { _soundtrackSource.volume = 0f; _soundtrackSource.Stop(); } catch { /* harmless: FailSoundtrack mutes it, RestoreAll destroys it */ } }
            if (!string.IsNullOrEmpty(reason) && _soundtrackPlan.Active)
                TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] StopSoundtrack: {reason}.");
        }

        private void DisposeSoundtrackPlayer()
        {
            if (_soundtrackPlayer != null)
            {
                try { _soundtrackPlayer.Stop(); } catch { /* harmless: the player is destroyed below */ }
                _soundtrackPlayer.errorReceived -= OnSoundtrackErrorReceived;
                Destroy(_soundtrackPlayer);
                _soundtrackPlayer = null;
            }
            if (_soundtrackDummyRT != null)
            {
                _soundtrackDummyRT.Release();
                Destroy(_soundtrackDummyRT);
                _soundtrackDummyRT = null;
            }
        }

        private AudioSource EnsureSoundtrackSource()
        {
            if (_soundtrackSource != null) return _soundtrackSource;

            var go = new GameObject("Y4NGZ_Soundtrack");
            DontDestroyOnLoad(go);
            _soundtrackSource = go.AddComponent<AudioSource>();
            if (_soundtrackSource == null)
            {
                TakeoverBootstrap.Log.LogWarning(
                    "[TakeoverManager] EnsureSoundtrackSource: AddComponent<AudioSource> returned null.");
                Destroy(go);
                return null;
            }

            _soundtrackSource.spatialBlend = 0f;
            _soundtrackSource.volume = _soundtrackPlan.Volume;
            _soundtrackSource.loop = true;
            _soundtrackSource.playOnAwake = false;
            return _soundtrackSource;
        }

        private void OnSoundtrackErrorReceived(VideoPlayer source, string message)
        {
            if (source == null || source != _soundtrackPlayer) return;
            FailSoundtrack($"the soundtrack video reported an error: {message}");
        }

        // ─────────────────────────────────────────────────────────────────────
        // Step 4 — Mumble Audio
        // ─────────────────────────────────────────────────────────────────────

        private void StartMumble()
        {
            if (_mumbleCoroutine != null || _mumbleSource != null) return;
            _mumbleCoroutine = StartCoroutine(PlayMumbleSequence());
        }

        private IEnumerator PlayMumbleSequence()
        {
            AudioClip[] mumbleClips = TakeoverBootstrap.MumbleClips;
            string mumbleSource = "bundle";
            if (_useQuotaProgressionPayload && _audio.Voices.Length > 0)
            {
                mumbleClips = _audio.Voices;
                mumbleSource = "config";
            }

            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] PlayMumbleSequence: entered. MumbleClips.Length={mumbleClips.Length} (source={mumbleSource})");
            if (mumbleClips.Length == 0)
            {
                TakeoverBootstrap.Log.LogWarning("[TakeoverManager] PlayMumbleSequence: no mumble clips loaded — yielding break.");
                yield break;
            }

            var sor = StartOfRound.Instance;
            if (sor == null)
                TakeoverBootstrap.Log.LogWarning("[TakeoverManager] PlayMumbleSequence: StartOfRound.Instance is null — position will default.");

            var mumbleGO = new GameObject("Y4NGZ_MumbleAudio");
            DontDestroyOnLoad(mumbleGO);
            _mumbleSource = mumbleGO.AddComponent<AudioSource>();
            if (_mumbleSource == null)
            {
                TakeoverBootstrap.Log.LogWarning("[TakeoverManager] PlayMumbleSequence: AddComponent<AudioSource> returned null — abort.");
                Destroy(mumbleGO);
                yield break;
            }

            if (sor?.speakerAudioSource != null)
                mumbleGO.transform.position = sor.speakerAudioSource.transform.position;
            else if (sor != null)
                mumbleGO.transform.position = sor.transform.position;

            _mumbleSource.spatialBlend = 0f;
            _mumbleSource.volume = Mathf.Min(TakeoverBootstrap.CfgMumbleVolume.Value * 1.6f, 1f);
            _mumbleSource.loop = false;
            _mumbleSource.playOnAwake = false;

            var hpf = mumbleGO.AddComponent<AudioHighPassFilter>();
            hpf.cutoffFrequency = 300f;
            hpf.highpassResonanceQ = 1.0f;

            var lpf = mumbleGO.AddComponent<AudioLowPassFilter>();
            lpf.cutoffFrequency = 2200f;
            lpf.lowpassResonanceQ = 1.5f;

            var dist = mumbleGO.AddComponent<AudioDistortionFilter>();
            dist.distortionLevel = 0.3f;

            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] PlayMumbleSequence: source ready. spatial={_mumbleSource.spatialBlend:F2} " +
                $"vol={_mumbleSource.volume:F2} clips={mumbleClips.Length} (source={mumbleSource}). Entering loop.");

            while (_takeoverActive && _audioBedOpen && _mumbleSource != null && mumbleClips.Length > 0)
            {
                var clip = mumbleClips[UnityEngine.Random.Range(0, mumbleClips.Length)];
                if (clip == null)
                {
                    TakeoverBootstrap.Log.LogWarning("[TakeoverManager] PlayMumbleSequence: picked null clip — skipping frame.");
                    yield return null;
                    continue;
                }

                _mumbleSource.clip = clip;
                _mumbleSource.Play();
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] PlayMumbleSequence: playing '{clip.name}' ({clip.length:F2}s) isPlaying={_mumbleSource.isPlaying}");

                float elapsed = 0f;
                while (elapsed < clip.length && _takeoverActive && _audioBedOpen)
                {
                    elapsed += Time.deltaTime;
                    yield return null;
                }

                if (!_takeoverActive || !_audioBedOpen || _mumbleSource == null) break;

                float gap = UnityEngine.Random.Range(0.4f, 1.2f);
                float gapElapsed = 0f;
                while (gapElapsed < gap && _takeoverActive && _audioBedOpen)
                {
                    gapElapsed += Time.deltaTime;
                    yield return null;
                }
            }
        }

        // Spatialized CRT snow burst anchored at the ship monitor bank, using the pre-cached clip.
        private void PlayStaticBurst()
        {
            AudioClip clip = CRTStatic.GetBurstClip();
            if (clip == null) return;

            var go = new GameObject("Y4NGZ_StaticBurst");
            var src = go.AddComponent<AudioSource>();
            if (src == null)
            {
                Destroy(go);
                return;
            }
            ConfigureSpatialMonitorBankAudio(src, ResolveMonitorBankPosition(), TakeoverHijackSynthesis.StaticBurstVolume, loop: false);
            src.PlayOneShot(clip);
            Destroy(go, 1.0f);
        }
    }
}
