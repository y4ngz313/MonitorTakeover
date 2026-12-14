using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        private void OverrideMonitors()
        {
            // Release any narrower GI/vanilla quota lease before this method's
            // full-wall lease snapshots the monitor state it must restore.
            QuotaUnlockAnnouncement.AbortForExternalTakeover();

            if (_generalImprovementsLeaseCoroutine != null)
            {
                StopCoroutine(_generalImprovementsLeaseCoroutine);
                _generalImprovementsLeaseCoroutine = null;
            }
            _generalImprovementsMonitorLease?.Release();
            _generalImprovementsMonitorLease = null;

            _overriddenRenderers.Clear();
            _savedHDRPState.Clear();
            _topMonitorOverlayImages.Clear();
            _disabledComponents.Clear();
            _disabledMonitorGraphics.Clear();
            _mediaPaintSites.Clear();
            _videoReelRawImage = null;

            var sor = StartOfRound.Instance;
            if (sor == null || _renderTexture == null) return;

            // With GeneralImprovements' UseBetterMonitors on, the vanilla
            // wall is still in the hierarchy but its MeshRenderers are disabled
            // and the visible screens are GI's own MonitorGroup(Clone) meshes.
            // Every section below either retargets onto those screens or stands
            // down with a log line — the one thing it must never do is paint the
            // hidden vanilla meshes and report a successful takeover.
            bool giMonitors = GeneralImprovementsMonitors.BetterMonitorsActive;

            // ── A) Top monitors ────────────────────────────────────────────────────
            // The top monitors are WorldSpace canvas elements. The BG Image components
            // (profitQuotaMonitorBGImage, deadlineMonitorBGImage) are RectTransforms
            // that are sized and positioned to match EXACTLY the physical screen face
            // of each monitor. We place a RawImage at the same RectTransform as each BG
            // so the video fits pixel-perfectly within the monitor boundaries.
            //
            // We do NOT override the Cube mesh mainTexture because that mesh covers the
            // full bezel/surround area, causing the video to bleed outside the screen face.
            // Under UseBetterMonitors there is no world-space quota/deadline
            // canvas on the face at all: GI renders those values into its own
            // screen materials. Both the vanilla rects and GI's clones are
            // parked off-face, so an overlay anchored to either is invisible and
            // disabling the graphics under it changes nothing. The GI screen
            // pass in section D covers these two monitors instead.
            if (giMonitors)
            {
                GeneralImprovementsMonitors.LogStandDown(
                    TakeoverBootstrap.Log,
                    "the takeover's top-monitor canvas overlay",
                    "quota/deadline are rendered into GI's screen materials, not the world-space canvas; " +
                    "the GI screen pass paints those monitors instead");
            }
            else try
            {
                // Resolve what is actually ON the monitor face. With
                // GeneralImprovements installed the visible quota/deadline
                // graphics are clones ('ProfitQuotaBG5', …), not the vanilla
                // StartOfRound references — disabling only the vanilla ones
                // left the quota counter reading through the whole takeover.
                Image profitBG            = ResolveVisibleMonitorGraphic(sor, sor.profitQuotaMonitorBGImage, "ProfitQuotaBG");
                Image deadlineBG          = ResolveVisibleMonitorGraphic(sor, sor.deadlineMonitorBGImage,    "DeadlineBG");
                TextMeshProUGUI profitTx  = ResolveVisibleMonitorGraphic(sor, sor.profitQuotaMonitorText,    "ProfitQuotaText");
                TextMeshProUGUI deadlineTx = ResolveVisibleMonitorGraphic(sor, sor.deadlineMonitorText,      "DeadlineText");

                DisableMonitorGraphic(sor.profitQuotaMonitorText);
                DisableMonitorGraphic(sor.profitQuotaMonitorBGImage);
                DisableMonitorGraphic(sor.deadlineMonitorText);
                DisableMonitorGraphic(sor.deadlineMonitorBGImage);
                DisableMonitorGraphic(profitTx);
                DisableMonitorGraphic(profitBG);
                DisableMonitorGraphic(deadlineTx);
                DisableMonitorGraphic(deadlineBG);

                _topMonitorOverlayImages.Clear();

                // Place a video RawImage exactly where each BG Image sits.
                // CopyRectTransform clones anchorMin/Max, pivot, anchoredPosition, sizeDelta.
                // Anchor to the VISIBLE graphic — the vanilla rect may be a
                // hidden off-face canvas when clones are in play.
                AddOverlayMatchingBG(profitBG);
                AddOverlayMatchingBG(deadlineBG);
                if (profitBG != sor.profitQuotaMonitorBGImage)
                    AddOverlayMatchingBG(sor.profitQuotaMonitorBGImage);
                if (deadlineBG != sor.deadlineMonitorBGImage)
                    AddOverlayMatchingBG(sor.deadlineMonitorBGImage);

                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] Top monitor overlays added: {_topMonitorOverlayImages.Count} " +
                    $"(profit='{(profitBG != null ? profitBG.name : "<none>")}', " +
                    $"deadline='{(deadlineBG != null ? deadlineBG.name : "<none>")}', " +
                    $"graphics disabled: {_disabledMonitorGraphics.Count}).");
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] Top monitor override: {ex.Message}");
            }

            // ── B) Bottom-left: pin MapScreenVideo RT to our Y4NGZ content ───────
            // Stopping the VP, swapping its clip or redirecting a RawImage is not
            // enough: the bottom-left monitor stays green because the RT contents
            // never become our video.
            //
            // So stop the VP entirely and Graphics.Blit our RT into
            // MapScreenVideo at the end of every frame via a coroutine. Whatever reads
            // MapScreenVideo (RawImage, mesh instance material, etc.) will then
            // display Y4NGZ without us needing to know which path drives the mesh.
            try
            {
                _levelDescWasEnabled = SetEnabled(sor.screenLevelDescription, false);

                if (sor.screenLevelVideoReel != null)
                {
                    var vr = sor.screenLevelVideoReel;
                    _savedVideoClip    = vr.clip;
                    _savedVideoLooping = vr.isLooping;
                    _savedVideoPlaying = vr.isPlaying;

                    // Capture the VP's target RT before stopping so we can blit into it.
                    // The per-frame _mapBlitCoroutine starts right after the 0.25 s entry static
                    // completes so video frames never fight entry static (#2226 D1).
                    _mapScreenRT = vr.targetTexture;
                    vr.Stop();
                }

                // Belt-and-suspenders: if a RawImage explicitly references
                // MapScreenVideo (by name), redirect it to our RT as well.
                var mapScreenUI = GameObject.Find("Systems/GameSystems/ItemSystems/MapScreenUI");
                if (mapScreenUI != null)
                {
                    foreach (var ri in mapScreenUI.GetComponentsInChildren<RawImage>(true))
                    {
                        if (ri.texture != null && ri.texture.name == "MapScreenVideo")
                        {
                            _videoReelRawImage      = ri;
                            _savedVideoReelTexture   = ri.texture;
                            ri.texture               = _renderTexture;
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] Bottom-left override: {ex.Message}");
            }

            // ── C) Bottom-left: Cube.001 mesh (mapScreen) ────────────────────────
            // The mapScreen is driven by a ManualCameraRenderer that rewrites
            // mesh material.mainTexture every frame. We must disable that MCR
            // BEFORE overriding the texture, otherwise it reassigns the camera's
            // RT on the very next Update and wins.
            try
            {
                // Under UseBetterMonitors the vanilla Cube.001 GameObject is
                // still there but its MeshRenderer is disabled, so the path
                // lookup below would resolve a mesh nothing draws. GI repoints
                // mapScreen at its BigMiddle frame, whose MScreen child is the
                // surface actually carrying the feed — paint that instead.
                MeshRenderer mapSurface = giMonitors
                    ? GeneralImprovementsMonitors.ResolveMapScreenSurface(sor?.mapScreen)
                    : null;
                var cube001 = giMonitors
                    ? (mapSurface != null ? mapSurface.gameObject : null)
                    : MonitorWallLookup.FindScreenObject(MonitorWallScreen.Cube001);
                if (giMonitors && cube001 == null)
                {
                    GeneralImprovementsMonitors.LogStandDown(
                        TakeoverBootstrap.Log,
                        "the takeover's map-screen override",
                        "GI's replacement map surface could not be resolved from StartOfRound.mapScreen");
                }
                if (cube001 != null)
                {
                    var mr = cube001.GetComponent<MeshRenderer>();
                    if (mr != null && GeneralImprovementsMonitors.IsHiddenByBetterMonitors(mr))
                    {
                        GeneralImprovementsMonitors.LogStandDown(
                            TakeoverBootstrap.Log,
                            $"the takeover's map-screen override on '{mr.gameObject.name}'",
                            "GI disabled that renderer, so painting it would draw nothing");
                        mr = null;
                    }
                    if (mr != null && !AlreadyOverridden(mr))
                    {
                        // Disable the mapScreen MCR (the one that drives Cube.001).
                        // Track in _disabledComponents for restore-time re-enable.
                        if (sor != null && sor.mapScreen != null)
                        {
                            _disabledComponents.Add((sor.mapScreen, sor.mapScreen.enabled));
                            sor.mapScreen.enabled = false;
                            TakeoverBootstrap.Log.LogInfo(
                                $"[TakeoverManager] Cube.001: disabled sor.mapScreen MCR on '{sor.mapScreen.gameObject.name}'.");
                        }
                        else
                        {
                            TakeoverBootstrap.Log.LogInfo("[TakeoverManager] Cube.001: sor.mapScreen null — relying on global MCR disable.");
                        }

                        if (giMonitors)
                        {
                            TakeoverBootstrap.Log.LogInfo(
                                $"[TakeoverManager] GeneralImprovements map surface '{GetHierarchyPath(mr.transform)}' delegated to the wall property-block lease.");
                        }
                        else
                        {
                            Texture origTex = mr.sharedMaterial != null ? mr.sharedMaterial.mainTexture : null;
                            _overriddenRenderers.Add((mr, origTex));
                            ApplyMonitorOverride(mr);
                            TakeoverBootstrap.Log.LogInfo("[TakeoverManager] Cube.001 overridden via HDRP write.");
                        }
                    }
                }
                else if (!giMonitors)
                    TakeoverBootstrap.Log.LogWarning("[TakeoverManager] Cube.001 not found.");
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] Bottom-left override: {ex.Message}");
            }

            // ── C2) SingleScreen by path ──────────────────────────────────────────
            // This is the remaining monitor mesh in MonitorWall, identified as
            // "SingleScreen".
            try
            {
                var singleScreen = MonitorWallLookup.FindScreenObject(MonitorWallScreen.SingleScreen);
                if (singleScreen != null)
                {
                    var mr = singleScreen.GetComponent<MeshRenderer>();
                    // GI keeps this GameObject and disables the renderer when it
                    // owns the wall. Standing down here (rather than assuming it
                    // is always hidden) keeps the pass correct for the GI configs
                    // that leave SingleScreen drawing.
                    if (mr != null && GeneralImprovementsMonitors.IsHiddenByBetterMonitors(mr))
                    {
                        GeneralImprovementsMonitors.LogStandDown(
                            TakeoverBootstrap.Log,
                            "the takeover's SingleScreen override",
                            "GI disabled that renderer, so painting it would draw nothing");
                        mr = null;
                    }
                    if (mr != null && !AlreadyOverridden(mr))
                    {
                        Texture origTex = mr.sharedMaterial != null ? mr.sharedMaterial.mainTexture : null;
                        _overriddenRenderers.Add((mr, origTex));
                        ApplyMonitorOverride(mr);
                        TakeoverBootstrap.Log.LogInfo("[TakeoverManager] SingleScreen overridden.");
                    }
                }
                else
                    TakeoverBootstrap.Log.LogWarning("[TakeoverManager] SingleScreen not found.");
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] SingleScreen override: {ex.Message}");
            }

            // ── D) MonitorWall brute-force: catches any remaining screens ────────
            // Cube, Cube.001, and SingleScreen are already handled above.
            // The top-right and bottom-left mesh faces are siblings inside MonitorWall
            // (likely Cube.002, Cube.003, etc.) — override ALL MeshRenderers there.
            // IsMonitorScreen skips BodyCam, Button and Overlay renderers.
            // Gated on CfgOverrideFifthMonitor so users can disable if it grabs too much.
            try
            {
                var monitorWall = MonitorWallLookup.FindWallRoot();

                if (monitorWall != null && TakeoverBootstrap.CfgOverrideFifthMonitor.Value)
                {
                    foreach (var r in monitorWall.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (r == null || AlreadyOverridden(r)) continue;
                        // GI's replacement group lives under MonitorWall too, so
                        // this sweep sees both the disabled vanilla meshes and
                        // GI's screens. Skip the former; the GI pass below owns
                        // the latter (their materials are GI's, not TerminalTex,
                        // so IsMonitorScreen would reject them anyway).
                        if (GeneralImprovementsMonitors.IsHiddenByBetterMonitors(r)) continue;
                        // IsHiddenByBetterMonitors only rejects the vanilla
                        // meshes GI disabled. GI's own MonitorGroup(Clone) lives
                        // under MonitorWall too and its frames (BigLeft, BigMiddle,
                        // TopGroupL, …) carry the literal TerminalTex material, so
                        // IsMonitorScreen accepts them; this sweep would write
                        // over GI-owned materials — the exact thing the GI monitor
                        // lease's property blocks exist to avoid, and on the wrong
                        // meshes besides (the frames are bezels; the screens are
                        // their LScreen/MScreen/Screen* children). D2's lease owns
                        // every GI surface; leave the whole group to it.
                        if (giMonitors && IsUnderGeneralImprovementsMonitorGroup(r.transform)) continue;
                        if (!IsMonitorScreen(r)) continue;   // skip buttons, BodyCam overlay, etc.
                        if (!MatchesAdditionalMonitorFilter(r)) continue;
                        try
                        {
                            Texture origTex = r.sharedMaterial != null ? r.sharedMaterial.mainTexture : null;
                            _overriddenRenderers.Add((r, origTex));
                            ApplyMonitorOverride(r);
                            TakeoverBootstrap.Log.LogInfo(
                                $"[TakeoverManager] Fifth monitor override: {GetHierarchyPath(r.transform)}");
                        }
                        catch (Exception ex)
                        {
                            WarnFailedOnce("Overriding a MonitorWall screen", "that screen may keep its own picture", ex);
                        }
                    }
                }
                else if (monitorWall != null)
                {
                    TakeoverBootstrap.Log.LogInfo("[TakeoverManager] Fifth-monitor pass skipped (CfgOverrideFifthMonitor=false).");
                }

                // ── D2) GeneralImprovements screens ──────────────────────────
                // A renderer-local property block leaves GI's material identity
                // untouched. The lease re-resolves the map plus every API screen,
                // surviving power toggles and MonitorGroup rebuilds without
                // teaching GI to persist our temporary takeover.
                if (giMonitors)
                {
                    _generalImprovementsMonitorLease = new GeneralImprovementsMonitorLease(
                        GeneralImprovementsMonitorLease.SurfaceSet.WholeWall);
                    bool initiallyBound = _generalImprovementsMonitorLease.Acquire(
                        _renderTexture, BuildGiSurfaceTextures(), out string leaseDetail);
                    _generalImprovementsLeaseCoroutine =
                        StartCoroutine(MaintainGeneralImprovementsMonitorLease());

                    if (initiallyBound)
                        TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] {leaseDetail}.");
                    else
                        TakeoverBootstrap.Log.LogWarning(
                            $"[TakeoverManager] {leaseDetail}; maintenance will bind the rebuilt wall when it appears.");
                }

                // No ship-wide RT scan: it hits BodyCamOverlayMesh(Clone)
                // (an OpenBodyCams overlay) whose custom shader renders black when
                // fed our RenderTexture, and which overlays the bottom-left monitor
                // region, making all monitors appear black during takeover.
                // To catch a different RT-backed overlay, add an explicit
                // allow-list here rather than a generic "any RT" scan.
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] MonitorWall/RT scan: {ex.Message}");
            }

            // ── E) Disable ManualCameraRenderer components entirely ────────────
            // Disabling just the cameras is not enough — the component's
            // Update/LateUpdate keeps resetting mesh material.mainTexture to the
            // camera's targetTexture every frame, overwriting our overrides.
            // Disabling the entire MonoBehaviour stops all of that.
            // NOTE: do NOT clear _disabledComponents here — section C may already
            // have recorded sor.mapScreen with its original enabled state.
            try
            {
                int added = 0;
                foreach (var mcr in FindObjectsOfType<ManualCameraRenderer>())
                {
                    if (mcr == null) continue;
                    if (AlreadyDisabled(mcr)) { mcr.enabled = false; continue; }
                    _disabledComponents.Add((mcr, mcr.enabled));
                    mcr.enabled = false;
                    added++;
                }
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] Disabled {_disabledComponents.Count} ManualCameraRenderer components (+{added} this pass).");
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] MCR disable: {ex.Message}");
            }

            // Post-override summary — flat list of every renderer we're driving.
            try
            {
                var names = new List<string>();
                foreach (var (r, _) in _overriddenRenderers)
                    if (r != null) names.Add(r.gameObject.name);
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] Override summary: {string.Join(", ", names)}");
            }
            catch { /* harmless: only the summary line is lost; the overrides are in place */ }

            AssignPerMonitorMedia();

            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] Override complete. MeshRenderers: {_overriddenRenderers.Count}, " +
                $"Canvas overlays: {_topMonitorOverlayImages.Count}, " +
                $"VideoReel RawImage: {(_videoReelRawImage != null ? "found" : "missing")}");

            StartCoroutine(RefreshGeneralImprovementsLeaseAfterDelay());
        }

        private IEnumerator MaintainGeneralImprovementsMonitorLease()
        {
            while (_takeoverActive && _generalImprovementsMonitorLease?.IsActive == true)
            {
                _generalImprovementsMonitorLease.Maintain();
                yield return GiLeaseRefresh;
            }
            _generalImprovementsLeaseCoroutine = null;
        }

        /// <summary>
        /// Per-binding textures for the GeneralImprovements wall, or null when there is
        /// nothing to split. Binding 0 is the lease's map screen and is pinned to the primary:
        /// the map surface is also what the bottom-left blit loop and the bridge scope drive, so
        /// giving it a different source would make one physical screen disagree with itself.
        /// </summary>
        private IReadOnlyList<Texture> BuildGiSurfaceTextures()
        {
            int playerCount = ActiveMediaPlayerCount;
            if (!_mediaPlan.Active || playerCount < 2) return null;

            int[] permutation = TakeoverMediaAssignment.BuildPermutation(_mediaPlan.Seed, playerCount);
            var textures = new List<Texture>(GiSurfaceTextureSlots) { _renderTexture };
            for (int index = 1; index < GiSurfaceTextureSlots; index++)
            {
                Texture texture = MediaTextureFor(
                    TakeoverMediaAssignment.PlayerForSurface(index, playerCount, permutation));
                textures.Add(texture != null ? texture : _renderTexture);
            }
            return textures;
        }

        // One forced lease pass two seconds after the override, outside the
        // periodic refresh's throttle.
        private IEnumerator RefreshGeneralImprovementsLeaseAfterDelay()
        {
            yield return new WaitForSeconds(2.0f);
            if (_generalImprovementsMonitorLease?.IsActive == true)
                _generalImprovementsMonitorLease.Maintain(force: true);
        }

        // Switch a quota/deadline graphic off for the takeover, remembering its
        // previous state. Ignores duplicates so passing both the vanilla
        // reference and a clone that resolved to the same object is harmless.
        private void DisableMonitorGraphic(Behaviour graphic)
        {
            if (graphic == null) return;
            for (int i = 0; i < _disabledMonitorGraphics.Count; i++)
                if (_disabledMonitorGraphics[i].graphic == graphic) return;

            _disabledMonitorGraphics.Add((graphic, graphic.enabled));
            graphic.enabled = false;
        }

        // Prefers the visible monitor-wall clone (GeneralImprovements names them
        // 'ProfitQuotaBG5', 'DeadlineText6', …) over the vanilla StartOfRound
        // reference, falling back to the vanilla one when no clone exists.
        // Monitor Takeover does not reference Ship Systems, so this lookup is
        // its own.
        private static T ResolveVisibleMonitorGraphic<T>(StartOfRound sor, T fallback, string namePrefix)
            where T : Behaviour
        {
            try
            {
                Transform container = sor != null && sor.profitQuotaMonitorBGImage != null
                    ? sor.profitQuotaMonitorBGImage.transform.parent
                    : null;
                if (container == null) return fallback;

                T best = null;
                int bestScore = int.MinValue;
                foreach (var candidate in container.GetComponentsInChildren<T>(true))
                {
                    if (candidate == null || candidate == fallback ||
                        !candidate.name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    int score = 0;
                    if (candidate.gameObject.activeInHierarchy) score += 4;
                    if (candidate.gameObject.activeSelf)        score += 2;
                    if (candidate.enabled)                      score += 1;
                    if (score > bestScore) { best = candidate; bestScore = score; }
                }

                return best != null ? best : fallback;
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning(
                    $"[TakeoverManager] Monitor clone resolve for '{namePrefix}' failed: {ex.Message}");
                return fallback;
            }
        }

        // Creates a RawImage child positioned and sized to exactly match a source
        // Image component's RectTransform — used to overlay video on each top monitor
        // face without bleeding onto the bezel.
        private void AddOverlayMatchingBG(Image bgImage)
        {
            if (bgImage == null || _renderTexture == null) return;
            var srcRect = bgImage.rectTransform;

            var overlayGO = new GameObject("Y4NGZ_MonitorOverlay");
            overlayGO.transform.SetParent(srcRect.parent, false);

            var rt = overlayGO.AddComponent<RectTransform>();
            rt.anchorMin        = srcRect.anchorMin;
            rt.anchorMax        = srcRect.anchorMax;
            rt.pivot            = srcRect.pivot;
            rt.anchoredPosition = srcRect.anchoredPosition;
            rt.sizeDelta        = srcRect.sizeDelta;
            rt.localScale       = Vector3.one;

            var ri = overlayGO.AddComponent<RawImage>();
            ri.texture = _renderTexture;
            ri.color   = Color.white;
            _topMonitorOverlayImages.Add(ri);
            // Painted with the primary here, and repainted by
            // AssignPerMonitorMedia only when a plan is active. The key is the SOURCE graphic's
            // hierarchy path, not the overlay's - the overlay was created a line ago and its
            // name is identical on every face, whereas the BG it matches is unique and is the
            // same path on every peer.
            if (_mediaPlan.Active)
                _mediaPaintSites.Add(new TakeoverMediaPaintSite(
                    new TakeoverMediaSurfaceKey("overlay:" + GetHierarchyPath(bgImage.transform), -1),
                    null,
                    ri));
        }

        // Bind the takeover RT to every property a monitor material might sample
        // from. The ship's monitors use HDRP/Lit, which reads _BaseColorMap (not
        // _MainTex). We also write emissive so the screens self-illuminate in
        // dim lighting — unlit HDRP albedo reads near-black in the dimmed ship.
        //
        // Saves originals the first time per renderer into _savedHDRPState so
        // RestoreAll can revert cleanly.
        // <paramref name="dedicatedScreenMesh"/> says the renderer is a screen
        // quad with no bezel triangles sharing its material — true for
        // GeneralImprovements' replacement monitors, which carry exactly one
        // material. The HDRP/Lit skip below exists only to protect the vanilla
        // Cube meshes' shared bezel submesh; applying it to a GI screen would
        // leave that screen unpainted.
        private void ApplyMonitorOverride(MeshRenderer mr, bool dedicatedScreenMesh = false)
        {
            if (mr == null || _renderTexture == null) return;

            // Override every material slot — this is what gives us 10/10 monitor
            // coverage on Cube.001 (multi-screen mesh). Slot-filtering by name
            // breaks coverage because the other screen submeshes don't share
            // the literal "TerminalTex" name on their material.
            Material[] mats;
            try { mats = mr.materials; } catch { return; }
            if (mats == null || mats.Length == 0) return;

            if (!_savedHDRPState.ContainsKey(mr))
            {
                var saved = new (bool, Texture, Texture, Texture, Texture, Color, bool, bool)[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null) continue;
                    // Slots 1/2 (HDRP/Unlit camera screens) have their own
                    // mainTexture (mapTexture / shipScreen1 / shipScreen2) —
                    // we must save it per-slot so RestoreAll can rebind the
                    // correct camera RT instead of reverting them all to the
                    // slot-0 sharedMaterial texture.
                    Texture origMain = null;
                    try { origMain = m.mainTexture; } catch { /* harmless: a shader without a main texture has none to save */ }
                    Texture origBC  = m.HasProperty("_BaseColorMap")     ? m.GetTexture("_BaseColorMap")     : null;
                    Texture origUC  = m.HasProperty("_UnlitColorMap")    ? m.GetTexture("_UnlitColorMap")    : null;
                    Texture origEm  = m.HasProperty("_EmissiveColorMap") ? m.GetTexture("_EmissiveColorMap") : null;
                    Color   origEmC = m.HasProperty("_EmissiveColor")    ? m.GetColor("_EmissiveColor")      : Color.black;
                    bool hadEmission    = m.IsKeywordEnabled("_EMISSION");
                    bool hadEmissiveMap = m.IsKeywordEnabled("_EMISSIVE_COLOR_MAP");
                    saved[i] = (true, origMain, origBC, origUC, origEm, origEmC, hadEmission, hadEmissiveMap);
                }
                _savedHDRPState[mr] = saved;
            }

            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null) continue;

                // The white frame surrounding the monitors comes from bezel
                // triangles in slot 0 (HDRP/Lit "TerminalTex") sampling bright
                // pixels of the Y4NGZ video. The bezel and the small in-frame
                // monitors share that submesh, so we can't skip slot 0
                // entirely without losing coverage.
                //
                // Trick: on HDRP/Lit slots, leave _BaseColorMap (the surface's
                // visible albedo) UNTOUCHED — that's what carries the chassis/
                // bezel art. We only paint the video into _EmissiveColorMap
                // with a moderate emissive multiplier. Result: bezel stays
                // looking like vanilla ship metal, and the small TerminalTex
                // screens still glow with the Y4NGZ feed via emissive.
                //
                // HDRP/Unlit slots (slots 1/2 on Cube.001 / Cube / SingleScreen)
                // are the actual large monitor TV screens — those still get the
                // full mainTexture + _BaseColorMap + bright emissive override
                // so they remain crisp and bright.
                string shaderName = (m.shader != null) ? m.shader.name : string.Empty;
                bool isShipSystemsPowerMaterial = IsShipSystemsPowerMaterial(m);
                bool shouldOverride = Y4NGZCompany.Core.TakeoverSubmeshFilter.ShouldOverrideSlot(
                    i, mats.Length, shaderName, dedicatedScreenMesh, isShipSystemsPowerMaterial);

                if (!shouldOverride)
                {
                    // Skip slot 0 metal monitor bezels and any non-power HDRP/Lit chassis submesh.
                    // Flipping savedSlots[i].overridden to false keeps entry/exit CRT static
                    // (SetAllMonitorTexture) and RestoreAll strictly off the bezel material (#2226 D1).
                    if (_savedHDRPState.TryGetValue(mr, out var savedSlots) &&
                        savedSlots != null && i < savedSlots.Length)
                    {
                        var s = savedSlots[i];
                        s.overridden = false;
                        savedSlots[i] = s;
                    }
                }
                else
                {
                    PaintScreenMaterial(m, _renderTexture);
                    if (_mediaPlan.Active)
                        _mediaPaintSites.Add(new TakeoverMediaPaintSite(
                            new TakeoverMediaSurfaceKey(GetHierarchyPath(mr.transform), i), m, null));
                }
            }
        }

        /// <summary>
        /// The screen-material write, in one place so a per-monitor reassignment paints exactly
        /// what the first pass painted, only with a different texture.
        /// </summary>
        private static void PaintScreenMaterial(Material m, Texture texture)
        {
            if (m == null || texture == null) return;
            TakeoverScreenPaint.SetTextures(m, texture);
            TakeoverScreenPaint.SetEmission(m, Color.white * 1.5f, true, true);
        }

        private bool AlreadyOverridden(MeshRenderer r)
        {
            foreach (var (existing, _) in _overriddenRenderers)
                if (existing == r) return true;
            return false;
        }

        private bool AlreadyDisabled(Behaviour b)
        {
            foreach (var (existing, _) in _disabledComponents)
                if (existing == b) return true;
            return false;
        }

        private static bool IsShipSystemsPowerMaterial(Material material)
        {
            if (material == null) return false;

            string materialName = material.name ?? string.Empty;
            if (materialName.IndexOf("LGUShipPower", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            Texture main = null;
            try { main = material.mainTexture; } catch { /* harmless: a shader without a main texture; the map checks below decide */ }
            if (IsShipSystemsPowerTexture(main)) return true;

            if (material.HasProperty("_BaseColorMap") && IsShipSystemsPowerTexture(material.GetTexture("_BaseColorMap")))
                return true;
            if (material.HasProperty("_UnlitColorMap") && IsShipSystemsPowerTexture(material.GetTexture("_UnlitColorMap")))
                return true;
            if (material.HasProperty("_EmissiveColorMap") && IsShipSystemsPowerTexture(material.GetTexture("_EmissiveColorMap")))
                return true;

            return false;
        }

        private static bool IsShipSystemsPowerTexture(Texture texture)
        {
            return texture != null
                && string.Equals(texture.name, "LGUShipSystems_PowerMonitorRT", StringComparison.Ordinal);
        }

        // Asks Core's monitor claim probes whether a registered claimant paints this
        // material. With no probe registered this reads false, so nothing is claim-owned
        // and the brute-force screen pass may use every screen it finds.
        internal static bool IsShipSystemsClaimOwnedMaterial(Material material) =>
            Y4NGZCore.Modules.Monitor.MonitorClaimProbes.IsClaimed(material);

        // True only for renderers that actually look like monitor screens —
        // i.e. their shared material is "TerminalTex" (the shared LC monitor
        // material). This excludes the red/grey buttons, their wood trim cubes,
        // and the OpenBodyCams BodyCamOverlayMesh(Clone).
        private static bool IsMonitorScreen(MeshRenderer r)
        {
            if (r == null) return false;
            var mat = r.sharedMaterial;
            if (mat == null) return false;

            // A claimant's renderers are painted by that claimant. Returning
            // false here keeps the brute-force pass from saving or overriding
            // them a second time.
            if (IsShipSystemsClaimOwnedMaterial(mat)) return false;

            var name = r.gameObject.name;
            if (name.Contains("BodyCam") || name.Contains("Button") ||
                name.Contains("Overlay")) return false;
            if (IsShipSystemsPowerMaterial(mat)) return true;
            // Material instances get an "(Instance)" suffix; StartsWith handles both.
            return mat.name.StartsWith("TerminalTex", StringComparison.Ordinal);
        }

        private static bool MatchesAdditionalMonitorFilter(MeshRenderer renderer)
        {
            string configured = TakeoverBootstrap.CfgAdditionalMonitorNameTokens?.Value;
            if (string.IsNullOrWhiteSpace(configured)) return true;

            string path = GetHierarchyPath(renderer.transform);
            string[] tokens = configured.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                if (token.Length > 0 && path.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static string GetHierarchyPath(Transform t)
        {
            if (t == null) return "<null>";
            var stack = new List<string>();
            while (t != null) { stack.Add(t.name); t = t.parent; }
            stack.Reverse();
            return string.Join("/", stack);
        }

        // True when this transform sits anywhere inside GeneralImprovements'
        // replacement wall. GI instantiates "MonitorGroup(Clone)" under the
        // vanilla MonitorWall, which is why the same ancestor-name test
        // Y4NGZCore's GI bridge uses is the right one here: it catches the
        // frames as well as the screens, and neither belongs to any pass but
        // the property-block lease.
        private static bool IsUnderGeneralImprovementsMonitorGroup(Transform transform)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                if (current.name != null &&
                    current.name.StartsWith("MonitorGroup", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Step 3b — MapScreenVideo RT pinning
        // ─────────────────────────────────────────────────────────────────────

        // Every end-of-frame, blit our Y4NGZ RT into the game's MapScreenVideo RT
        // so the bottom-left monitor mesh (and any RawImage referencing the RT)
        // shows Y4NGZ content. Runs until the takeover ends; VP is stopped, so
        // nothing else is writing to MapScreenVideo during the blit window.
        private IEnumerator BlitMapScreenLoop()
        {
            var eof = new WaitForEndOfFrame();
            while (_takeoverActive && _mapScreenRT != null && _renderTexture != null)
            {
                yield return eof;
                try { Graphics.Blit(_renderTexture, _mapScreenRT); }
                catch (Exception ex)
                {
                    WarnFailedOnce("Copying the takeover picture to the map screen", "the map screen may not show it", ex);
                }
            }
        }

        private void StartMapScreenBlitIfNeeded()
        {
            if (_mapBlitCoroutine != null || _mapScreenRT == null || _renderTexture == null)
                return;

            _mapBlitCoroutine = StartCoroutine(BlitMapScreenLoop());
            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] Pinning MapScreenVideo RT ({_mapScreenRT.width}x{_mapScreenRT.height}) to Y4NGZ via per-frame Blit.");
        }

        private void StopMapScreenBlit()
        {
            if (_mapBlitCoroutine == null) return;
            StopCoroutine(_mapBlitCoroutine);
            _mapBlitCoroutine = null;
        }

        /// <summary>
        /// Hands the overridden monitor surfaces from the 0.25 s entry CRT static over to the
        /// live takeover RenderTexture(s) and begins the MapScreenVideo per-frame blit.
        /// </summary>
        private void BindMonitorsToLiveTakeoverFeed()
        {
            if (_renderTexture == null) return;

            SetAllMonitorTexture(_renderTexture);
            if (_mediaPlan.Active)
            {
                AssignPerMonitorMedia();
                if (_generalImprovementsMonitorLease?.IsActive == true)
                {
                    _generalImprovementsMonitorLease.Acquire(
                        _renderTexture, BuildGiSurfaceTextures(), out _);
                }
            }
            StartMapScreenBlitIfNeeded();
        }

        /// <summary>
        /// Stops _mapBlitCoroutine and all active video/mirror blits BEFORE the 0.25 s exit CRT
        /// static begins so decoded video frames never fight static or flash monitor surfaces (#2226 D1).
        /// </summary>
        private void StopLiveMonitorFeedsForExit()
        {
            StopMapScreenBlit();
            if (_videoFallbackCoroutine != null)
            {
                StopCoroutine(_videoFallbackCoroutine);
                _videoFallbackCoroutine = null;
            }
            StopSignalLostStatic("exit CRT static");
            StopAdditionalMediaPlayback();
            if (_videoPlayer != null)
            {
                try { _videoPlayer.Pause(); } catch { /* harmless: destroyed in RestoreAll */ }
            }
        }

        // Sets every overridden monitor screen surface to a given texture, strictly skipping
        // non-overridden submesh indices (such as slot 0 metal monitor bezels, #2226 D1).
        private void SetAllMonitorTexture(Texture tex)
        {
            if (tex == null) return;

            ShipSystemsTakeoverBridge.UpdateExternalMonitorTakeoverTexture(tex);
            _generalImprovementsMonitorLease?.UpdateTexture(tex);

            foreach (var img in _topMonitorOverlayImages)
                if (img != null) img.texture = tex;

            if (_videoReelRawImage != null)
                _videoReelRawImage.texture = tex;

            if (_mapBlitCoroutine == null && _mapScreenRT != null)
            {
                try { Graphics.Blit(tex, _mapScreenRT); }
                catch { /* harmless if RT was released externally */ }
            }

            foreach (var (r, _) in _overriddenRenderers)
            {
                try
                {
                    if (r == null) continue;
                    if (!_savedHDRPState.TryGetValue(r, out var savedSlots) || savedSlots == null)
                        continue;

                    var mats = r.materials;
                    if (mats == null) continue;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        // Strictly skip non-overridden slots (never touch slot 0 metal bezels).
                        if (i >= savedSlots.Length || !savedSlots[i].overridden)
                            continue;

                        var m = mats[i];
                        if (m == null) continue;
                        TakeoverScreenPaint.SetTextures(m, tex);
                    }
                }
                catch (Exception ex)
                {
                    WarnFailedOnce("Painting a CRT transition frame on a monitor", "that screen may skip the transition", ex);
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        private static bool SetEnabled(Behaviour component, bool enabled)
        {
            if (component == null) return false;
            bool was = component.enabled;
            component.enabled = enabled;
            return was;
        }
    }
}
