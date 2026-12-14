using System;
using System.Collections;
using UnityEngine;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        // ─────────────────────────────────────────────────────────────────────
        // Public API
        // ─────────────────────────────────────────────────────────────────────

        internal void BeginTakeover(bool skipOrbitDelay = false)
        {
            if (_takeoverActive) return;
            _useQuotaProgressionPayload = true;
            CRTStatic.EnsurePrePrimed();
            QuotaProgressionRegistry.PrepareHostTakeoverPayload(DialoguePool);
            QuotaProgressionRegistry.EnsureTakeoverAudioPrepared(DialoguePool, this);
            _activeDialoguePool = DialoguePool;
            _onTakeoverFinished = null;
            if (_takeoverCoroutine != null) StopCoroutine(_takeoverCoroutine);
            _takeoverCoroutine = StartCoroutine(TakeoverSequence(
                skipOrbitDelay ? 0f : TakeoverBootstrap.CfgOrbitDelay.Value));
        }

        internal void ForceRestore(string reason)
        {
            if (!_takeoverActive)
            {
                RestoreHUD(immediate: true);
                return;
            }
            QuotaUnlockAnnouncement.ClearDebugReplay();
            TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] ForceRestore: {reason}");
            if (_takeoverCoroutine != null) { StopCoroutine(_takeoverCoroutine); _takeoverCoroutine = null; }
            StopCabinLightGlow();
            if (_restoreLightsCoroutine != null) { StopCoroutine(_restoreLightsCoroutine); _restoreLightsCoroutine = null; }
            if (_audioFadeCoroutine != null) { StopCoroutine(_audioFadeCoroutine); _audioFadeCoroutine = null; }
            _onTakeoverFinished = null;
            _activeDialoguePool = DialoguePool;
            RestoreAll(immediate: true);

            _takeoverActive = false;

            if (!_applicationQuitting)
                Patches.OnTakeoverAbandoned();
        }

        // ─────────────────────────────────────────────────────────────────────
        // Master Sequence (#2226 D1)
        // ─────────────────────────────────────────────────────────────────────

        private IEnumerator TakeoverSequence(float orbitDelay)
        {
            _takeoverActive = true;
            _mediaLengthPending = false;
            _mediaLengthSeconds = 0d;
            _soundtrackPlan = default;
            _soundtrackConfirmed = false;
            _audio = TakeoverAudioSnapshot.Empty;
            _audioBedOpen = false;
            _droneSuppressed = false;
            _mumbleSuppressed = false;

            // Phase 0 — Pre-prime procedural clips, static Texture2Ds, RenderTexture, and
            // VideoPlayer.Prepare() BEFORE t=0 during the >= 2.0 s silent preparation window.
            PrePrimeVideoForUpcomingTakeover();

            float preSequenceDelay = TakeoverAudioPolicy.PreSequenceDelaySeconds(orbitDelay);
            if (preSequenceDelay > orbitDelay)
            {
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] Orbit Delay {Mathf.Max(0f, orbitDelay):F1}s is shorter than the "
                    + $"{preSequenceDelay:F1}s audio preparation window; starting after the window.");
            }

            if (preSequenceDelay > 0f)
                yield return new WaitForSeconds(preSequenceDelay);

            if (StartOfRound.Instance == null || !StartOfRound.Instance.inShipPhase)
            {
                DisposePrePrimedVideoAndTexture();
                _takeoverActive = false;
                TakeoverBootstrap.Log.LogInfo(
                    "[TakeoverManager] Takeover abandoned: the ship left orbit before it started.");
                Patches.OnTakeoverAbandoned();
                yield break;
            }

            var sor = StartOfRound.Instance;
            if (sor.speakerAudioSource != null)
            {
                _savedSpeakerVolume = sor.speakerAudioSource.volume;
                sor.speakerAudioSource.volume = 0f;
                _speakerVolumeSaved = true;
            }

            float duration = TakeoverBootstrap.CfgTakeoverDuration.Value;
            float takeoverStartedAt = Time.time;

            if (_useQuotaProgressionPayload)
                _audio = TakeoverAudioOverrides.Capture();

            _soundtrackPlan = _useQuotaProgressionPayload
                ? TakeoverSoundtrack.ResolvePlan(
                    QuotaProgressionRegistry.GetSoundtrackPlan(),
                    QuotaProgressionRegistry.GetCurrentPayload(DialoguePool).MediaFile,
                    _audio.Soundtrack)
                : default;
            _audioBedOpen = true;
            OpenBodyCamsCompat.Suppress();
            SetupVideo();
            StartSoundtrack();

            _mediaPlan = _useQuotaProgressionPayload ? TakeoverMediaPlan.Resolve() : default;
            if (_mediaPlan.Active)
                SetupAdditionalMediaPlayers(
                    _mediaPlan, looping: QuotaProgressionRegistry.LoopVideo);

            // Phase 1 — Immediate hijack at t=0 (no 1.5-2.5 s vanilla alarm delay):
            // 1) Keep all 4 red alarm lamps strictly OFF; smoothly dim cabin lights into a soft
            //    phosphor-teal CRT glow concurrently.
            FindAlarmLamps();
            if (TakeoverBootstrap.CfgDimLights.Value)
                StartCabinLightGlow();

            // 2) Spatialized (0.75 blend at monitor bank) one-shot broadcast-hijack sting + 55 Hz CRT hum.
            PlayAlarm();
            StartDrone();

            // 3) Hide HUD without triggering HUDAnimator blur.
            if (TakeoverBootstrap.CfgHideHUD.Value)
                HideHUD();

            // 4) Override monitors immediately with symmetric 0.25 s entry CRT static on
            //    overridden screen submeshes while the pre-primed VideoPlayer flushes frame 0.
            Texture initialStatic = CRTStatic.GetStaticFrame(0);
            ShipSystemsTakeoverBridge.BeginExternalMonitorTakeover(
                initialStatic != null ? initialStatic : (Texture)_renderTexture);
            OverrideMonitors();
            KickVideoPlaybackDuringEntryStatic();
            yield return StartCoroutine(RunMonitorStaticTransition(
                TakeoverHijackSynthesis.EntryStaticSeconds));

            // Hand screens over to the live takeover video RenderTexture (0 black-RT pop-in frames).
            yield return StartCoroutine(PrimeVideoForDisplay());
            if (_useQuotaProgressionPayload
                && QuotaProgressionRegistry.HoldForWholeVideo
                && _usingConfiguredVideoSource)
            {
                StartCoroutine(AdoptConfiguredMediaLength());
            }
            BindMonitorsToLiveTakeoverFeed();

            // Phase 2 — Voices + Typewriter dialogue + Hold.
            if (SoundtrackSilencesBed)
                _mumbleSuppressed = true;
            else
                StartMumble();

            var dialoguePool = _activeDialoguePool ?? DialoguePool;
            string passage;
            if (_useQuotaProgressionPayload)
                passage = QuotaProgressionRegistry.GetCurrentPayload(DialoguePool).Dialogue;
            else
                passage = dialoguePool[UnityEngine.Random.Range(0, dialoguePool.Length)];
            StartCoroutine(ShowDialogue(passage));

            while ((Time.time - takeoverStartedAt) < duration || _mediaLengthPending)
            {
                if (_mediaLengthSeconds > 0d) duration = (float)_mediaLengthSeconds;
                yield return null;
            }

            // Phase 3 — Symmetric 0.25 s exit CRT static + 0.35 s audio fade + overlapping light restore.
            yield return StartCoroutine(ExitTransitionAndRestoreCoroutine());
            _takeoverActive = false;
            _takeoverCoroutine = null;

            var onFinished = _onTakeoverFinished;
            _onTakeoverFinished = null;
            _activeDialoguePool = DialoguePool;

            try { onFinished?.Invoke(); }
            catch (Exception ex) { TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] onFinished callback failed: {ex.Message}"); }

            RaiseTakeoverEnded();
        }

        private static void RaiseTakeoverEnded()
        {
            try { OnTakeoverEnded?.Invoke(); }
            catch (Exception ex) { TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] OnTakeoverEnded handler failed: {ex.Message}"); }
        }

        // Cycles pre-cached CRT static frames strictly across overridden screen submeshes (never slot 0 bezels).
        private IEnumerator RunMonitorStaticTransition(float durationSeconds)
        {
            float spent = 0f;
            int frameIndex = 0;
            int frameCount = Math.Max(1, CRTStatic.CachedStaticFrameCount);
            float nextSwapAt = 0f;

            while (spent < durationSeconds)
            {
                if (spent >= nextSwapAt)
                {
                    Texture2D frame = CRTStatic.GetStaticFrame(frameIndex);
                    frameIndex = (frameIndex + 1) % frameCount;
                    if (frame != null)
                        SetAllMonitorTexture(frame);
                    nextSwapAt += TakeoverHijackSynthesis.StaticFrameStepSeconds;
                }

                yield return null;
                spent += Time.deltaTime;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Exit CRT Static + Overlapping Light Restore & 0.35 s Audio Fade
        // ─────────────────────────────────────────────────────────────────────

        private IEnumerator ExitTransitionAndRestoreCoroutine()
        {
            _audioBedOpen = false;
            if (_dialogueCanvasGO != null) { Destroy(_dialogueCanvasGO); _dialogueCanvasGO = null; }

            // 1) Stop _mapBlitCoroutine and active video/mirror playback BEFORE starting exit static
            //    so video frames never fight static or flash monitor surfaces (#2226 D1).
            StopLiveMonitorFeedsForExit();

            // 2) Overlap RestoreLights() with the exit screen transition and screen restore.
            StopCabinLightGlow();
            if (TakeoverBootstrap.CfgDimLights.Value && _savedLights.Count > 0)
                _restoreLightsCoroutine = StartCoroutine(RestoreLights());

            // 3) Smoothly fade out all active takeover audio sources over 0.35 s.
            _audioFadeCoroutine = StartCoroutine(
                FadeOutTakeoverAudio(TakeoverHijackSynthesis.ExitAudioFadeSeconds));

            // 4) Symmetric 0.25 s exit CRT static strictly on overridden screen submeshes (skipping slot 0 bezels).
            PlayStaticBurst();
            yield return StartCoroutine(RunMonitorStaticTransition(TakeoverHijackSynthesis.ExitStaticSeconds));

            // 5) Restore monitors, MCRs, bridges, and HUD immediately as exit static ends, while
            //    the overlapping light restore and remaining ~0.10 s audio fade complete smoothly.
            RestoreMonitorSurfacesAndHud(immediate: false);

            while (_audioFadeCoroutine != null)
                yield return null;
            DestroyAudioAndVideoTempObjects();

            while (_restoreLightsCoroutine != null)
                yield return null;
        }

        private void RestoreAll(bool immediate)
        {
            RestoreMonitorSurfacesAndHud(immediate);

            if (immediate)
            {
                StopCabinLightGlow();
                if (_restoreLightsCoroutine != null)
                {
                    StopCoroutine(_restoreLightsCoroutine);
                    _restoreLightsCoroutine = null;
                }
                foreach (var (l, origI, origC) in _savedLights)
                {
                    try { if (l != null) { l.intensity = origI; l.color = origC; } }
                    catch (Exception ex)
                    {
                        WarnFailedOnce("Restoring a ship light", "it may stay dimmed", ex);
                    }
                }
                _savedLights.Clear();

                if (_audioFadeCoroutine != null)
                {
                    StopCoroutine(_audioFadeCoroutine);
                    _audioFadeCoroutine = null;
                }
            }

            DestroyAudioAndVideoTempObjects();
        }

        private void RestoreMonitorSurfacesAndHud(bool immediate)
        {
            var sor = StartOfRound.Instance;

            RestoreHUD(immediate);

            try
            {
                foreach (var (graphic, wasEnabled) in _disabledMonitorGraphics)
                    SetEnabled(graphic, wasEnabled);
            }
            catch (Exception ex)
            {
                WarnFailedOnce("Restoring the quota and deadline monitor graphics", "some may stay hidden", ex);
            }
            _disabledMonitorGraphics.Clear();

            if (sor != null)
            {
                try
                {
                    var vr = sor.screenLevelVideoReel;
                    if (vr != null)
                    {
                        vr.Stop();
                        vr.clip = _savedVideoClip;
                        vr.isLooping = _savedVideoLooping;
                        if (_savedVideoPlaying && _savedVideoClip != null) vr.Play();
                    }
                    SetEnabled(sor.screenLevelDescription, _levelDescWasEnabled);
                }
                catch (Exception ex)
                {
                    WarnFailedOnce("Restoring the moon video reel and description", "that monitor may stay blank", ex);
                }
            }

            if (_videoReelRawImage != null)
            {
                try { _videoReelRawImage.texture = _savedVideoReelTexture; }
                catch (Exception ex)
                {
                    WarnFailedOnce("Restoring the map screen's video image", "it may keep the takeover picture", ex);
                }
                _videoReelRawImage = null;
                _savedVideoReelTexture = null;
            }

            foreach (var img in _topMonitorOverlayImages)
            {
                if (img == null) continue;
                try
                {
                    img.enabled = false;
                    img.texture = null;
                    img.gameObject.SetActive(false);
                    Destroy(img.gameObject);
                }
                catch (Exception ex)
                {
                    WarnFailedOnce("Removing a top-monitor overlay", "it may stay over its monitor", ex);
                }
            }
            _topMonitorOverlayImages.Clear();

            if (_generalImprovementsLeaseCoroutine != null)
            {
                StopCoroutine(_generalImprovementsLeaseCoroutine);
                _generalImprovementsLeaseCoroutine = null;
            }
            _generalImprovementsMonitorLease?.Release();
            _generalImprovementsMonitorLease = null;

            foreach (var (component, wasEnabled) in _disabledComponents)
            {
                try { if (component != null) component.enabled = wasEnabled; }
                catch (Exception ex)
                {
                    WarnFailedOnce("Re-enabling a monitor's ManualCameraRenderer", "its camera feed may not come back", ex);
                }
            }
            _disabledComponents.Clear();

            foreach (var (r, origTex) in _overriddenRenderers)
            {
                try
                {
                    if (r == null) continue;
                    var mats = r.materials;
                    _savedHDRPState.TryGetValue(r, out var savedSlots);

                    // Only touch sharedMaterial when slot 0 was itself overridden (dedicated/power mesh);
                    // never write back to untouched slot 0 metal bezel assets.
                    if (r.sharedMaterial != null && savedSlots != null && savedSlots.Length > 0 && savedSlots[0].overridden)
                        r.sharedMaterial.mainTexture = origTex;

                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null) continue;
                        if (savedSlots == null || i >= savedSlots.Length) continue;
                        var s = savedSlots[i];
                        if (!s.overridden) continue;

                        TakeoverScreenPaint.SetTextures(m, s.mainTex, s.baseColor, s.unlitColor, s.emissive);
                        TakeoverScreenPaint.SetEmission(m, s.emissiveColor, s.hadEmissionKW, s.hadEmissiveMapKW);
                    }
                    r.SetPropertyBlock(null);
                }
                catch (Exception ex)
                {
                    WarnFailedOnce("Restoring a monitor's materials", "its screen may keep the takeover picture", ex);
                }
            }
            _overriddenRenderers.Clear();
            _savedHDRPState.Clear();

            if (_speakerVolumeSaved && sor?.speakerAudioSource != null)
            {
                sor.speakerAudioSource.volume = _savedSpeakerVolume;
                _speakerVolumeSaved = false;
            }

            StopMapScreenBlit();
            _mapScreenRT = null;

            OpenBodyCamsCompat.Restore();
            ShipSystemsTakeoverBridge.EndExternalMonitorTakeover();
        }

        private void DestroyAudioAndVideoTempObjects()
        {
            if (_videoFallbackCoroutine != null) { StopCoroutine(_videoFallbackCoroutine); _videoFallbackCoroutine = null; }
            if (_signalLostCoroutine != null) { StopCoroutine(_signalLostCoroutine); _signalLostCoroutine = null; }
            _usingConfiguredVideoSource = false;
            _prePrimedVideoPath = null;
            if (_videoPlayer != null)
            {
                _videoPlayer.errorReceived -= OnVideoErrorReceived;
                _videoPlayer.prepareCompleted -= OnVideoPrepareCompleted;
                Destroy(_videoPlayer);
                _videoPlayer = null;
            }

            _audioBedOpen = false;
            _droneSuppressed = false;
            _mumbleSuppressed = false;
            _soundtrackConfirmed = false;
            if (_soundtrackCoroutine != null) { StopCoroutine(_soundtrackCoroutine); _soundtrackCoroutine = null; }
            DisposeSoundtrackPlayer();
            if (_soundtrackSource != null) { Destroy(_soundtrackSource.gameObject); _soundtrackSource = null; }
            _soundtrackPlan = default;
            if (_mumbleCoroutine != null) { StopCoroutine(_mumbleCoroutine); _mumbleCoroutine = null; }
            if (_alarmSource != null) { Destroy(_alarmSource.gameObject); _alarmSource = null; }
            if (_droneSource != null) { Destroy(_droneSource.gameObject); _droneSource = null; }
            if (_mumbleSource != null) { Destroy(_mumbleSource.gameObject); _mumbleSource = null; }
            _audio = TakeoverAudioSnapshot.Empty;
            TakeoverAudioOverrides.ReleaseCapture();
            if (_dialogueCanvasGO != null) { Destroy(_dialogueCanvasGO); _dialogueCanvasGO = null; }

            DestroyAdditionalMediaPlayers();
            if (_renderTexture != null)
            {
                _renderTexture.Release();
                Destroy(_renderTexture);
                _renderTexture = null;
            }
            if (_customImageTexture != null)
            {
                Destroy(_customImageTexture);
                _customImageTexture = null;
            }
            _savedVideoClip = null;
        }
    }
}
