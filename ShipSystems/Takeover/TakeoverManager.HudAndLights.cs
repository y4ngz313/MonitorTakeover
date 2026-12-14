using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Experience.UITheme;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        // ─────────────────────────────────────────────────────────────────────
        // Step 1 — Cabin Lights (Smooth Phosphor-Teal CRT Glow, #2226 D1)
        // ─────────────────────────────────────────────────────────────────────

        private void StartCabinLightGlow()
        {
            StopCabinLightGlow();
            if (_restoreLightsCoroutine != null)
            {
                StopCoroutine(_restoreLightsCoroutine);
                _restoreLightsCoroutine = null;
            }

            if (_savedLights.Count == 0)
            {
                GameObject shipGO = GameObject.Find("Environment/HangarShip")
                                 ?? GameObject.Find("HangarShip");
                Light[] lights = shipGO != null
                    ? shipGO.GetComponentsInChildren<Light>(true)
                    : FindObjectsOfType<Light>();

                foreach (var l in lights)
                {
                    if (l == null || !l.gameObject.activeInHierarchy || !l.enabled || IsAlarmLamp(l)) continue;
                    _savedLights.Add((l, l.intensity, l.color));
                }
            }

            if (_savedLights.Count > 0)
                _lightGlowCoroutine = StartCoroutine(CabinLightGlowLoop());
        }

        private void StopCabinLightGlow()
        {
            if (_lightGlowCoroutine != null)
            {
                StopCoroutine(_lightGlowCoroutine);
                _lightGlowCoroutine = null;
            }
        }

        // Smoothly dims ship cabin lights into a continuous sine + Perlin phosphor-teal CRT glow
        // without blocking monitor override and without any harsh 3 Hz square-wave strobing.
        private IEnumerator CabinLightGlowLoop()
        {
            float elapsed = 0f;
            while (_takeoverActive)
            {
                float targetDim = TakeoverBootstrap.CfgLightDimIntensity.Value;
                foreach (var (l, origI, origC) in _savedLights)
                {
                    if (l == null) continue;
                    var sample = Y4NGZCompany.Core.TakeoverCabinLightCurve.EvaluateGlow(
                        origI, origC.r, origC.g, origC.b, targetDim, elapsed);
                    l.intensity = sample.Intensity;
                    l.color = new Color(sample.R, sample.G, sample.B, origC.a);
                }
                elapsed += Time.deltaTime;
                yield return null;
            }
            _lightGlowCoroutine = null;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Step 2 — HUD
        // ─────────────────────────────────────────────────────────────────────

        private void HideHUD()
        {
            if (HUDManager.Instance == null) return;

            // Re-entrancy guard: a second walk while the HUD is hidden would leak
            // claims, so a live hide simply re-asserts instead.
            if (_hudHidden)
            {
                TakeoverBootstrap.Log.LogInfo(
                    $"[TakeoverManager] HideHUD: already hidden ({_hudHold.ClaimedGroupCount} groups, " +
                    $"{_hudHold.AddedGroupCount} added, {_hiddenHotbarObjects.Count} hotbar objects) — re-asserting.");
                ReassertHiddenHUD();
                return;
            }

            _hudHidden = true;
            try
            {
                // Walk the whole HUD canvas — not just HUDContainer. Elements like
                // the hotbar parent and third-party HUD overlays (ShadowStep's
                // [G] cooldown label, etc.) hang directly off the canvas root as
                // siblings of HUDContainer, so scoping to HUDContainer would leave them
                // visible during takeover.
                Transform scanRoot = HUDManager.Instance.HUDContainer != null
                    ? HUDManager.Instance.HUDContainer.transform.parent   // canvas root
                    : (HUDManager.Instance.playerScreenTexture != null
                        ? HUDManager.Instance.playerScreenTexture.canvas?.transform
                        : null);
                if (scanRoot == null) scanRoot = HUDManager.Instance.HUDContainer?.transform;
                if (scanRoot == null) return;

                // Hide every existing CanvasGroup under the canvas.
                foreach (var cg in scanRoot.GetComponentsInChildren<CanvasGroup>(true))
                {
                    _hudHold.Claim(cg, HudElementFor(cg), HudTransitionFade.Seconds);
                }

                // Some HUD roots (including third-party overlays) don't carry a
                // CanvasGroup. Add one temporarily so they hide too, then remove
                // it only after every holder and the restoration fade have finished.
                // Skip any child that is an ancestor of playerScreenTexture —
                // in stock LC, PST sits at Canvas/Panel/GameObject/PlayerScreen,
                // so adding a zeroed CG to 'Panel' blacks out the 3D viewport.
                Transform pstForSkip = HUDManager.Instance.playerScreenTexture != null
                    ? HUDManager.Instance.playerScreenTexture.transform : null;
                foreach (Transform child in scanRoot)
                {
                    if (child == null) continue;
                    if (child.GetComponent<CanvasGroup>() != null) continue;
                    if (pstForSkip != null && IsAncestorOrSelf(child, pstForSkip))
                    {
                        TakeoverBootstrap.Log.LogInfo(
                            $"[TakeoverManager] HideHUD: skipping '{child.name}' (ancestor of playerScreenTexture).");
                        continue;
                    }
                    var cg = child.gameObject.AddComponent<CanvasGroup>();
                    _hudHold.Claim(cg, HudElementFor(cg), HudTransitionFade.Seconds, added: true);
                }

                // Belt-and-suspenders for the item hotbar / toolbar: walk up from
                // itemSlotIconFrames[0] to the first ancestor with a Canvas and
                // add a zeroed CanvasGroup on it. Needed because the hotbar lives
                // on a Canvas that is not always a descendant of scanRoot
                // (varies by LC version / installed mods).
                try
                {
                    var frames = HUDManager.Instance.itemSlotIconFrames;
                    if (frames != null && frames.Length > 0)
                    {
                        foreach (var img in frames)
                        {
                            if (img == null) continue;
                            Transform walk = img.transform;
                            while (walk != null && walk.GetComponent<Canvas>() == null)
                                walk = walk.parent;
                            if (walk == null) continue;
                            // The hotbar frequently shares the same root Canvas as
                            // HUDContainer. That same Canvas also renders
                            // HUDManager.playerScreenTexture (the RawImage that
                            // displays the player camera's RenderTexture — i.e. the
                            // 3D game view). Adding a zeroed CanvasGroup to the
                            // shared root hides the entire viewport, leaving only
                            // our separately-created dialogue overlay visible.
                            // Skip when walk == scanRoot; the per-CanvasGroup pass
                            // above has already hidden the hotbar's own siblings.
                            if (walk == scanRoot)
                            {
                                TakeoverBootstrap.Log.LogInfo(
                                    "[TakeoverManager] HideHUD: hotbar canvas is the shared root — skipping to preserve player view.");
                                break;
                            }
                            HideHUDAncestor(walk);
                            break;   // one hotbar canvas is enough
                        }
                    }
                }
                catch (Exception ex2)
                {
                    TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] HideHUD hotbar: {ex2.Message}");
                }

                // Per-icon hotbar hide: toggle each item slot icon + frame
                // GameObject off individually. This is the safe way to make
                // the hotbar disappear — the canvas itself is shared with the
                // player viewport, so we can't zero it as a whole. The
                // round-end report deactivates these exact GameObjects too, so
                // activeSelf is snapshotted and restored by the shared registry
                // rather than by whichever of us releases last.
                try
                {
                    _hiddenHotbarObjects.Clear();
                    var hud = HUDManager.Instance;
                    if (hud != null)
                    {
                        if (hud.itemSlotIcons != null)
                        {
                            foreach (var img in hud.itemSlotIcons)
                            {
                                if (img == null) continue;
                                var go = img.gameObject;
                                HudSuppressionRegistry.SuppressObject(go, HudSuppressionHolders.MonitorTakeover);
                                _hiddenHotbarObjects.Add(go);
                            }
                        }
                        if (hud.itemSlotIconFrames != null)
                        {
                            foreach (var img in hud.itemSlotIconFrames)
                            {
                                if (img == null) continue;
                                var go = img.gameObject;
                                HudSuppressionRegistry.SuppressObject(go, HudSuppressionHolders.MonitorTakeover);
                                _hiddenHotbarObjects.Add(go);
                            }
                        }
                        TakeoverBootstrap.Log.LogInfo(
                            $"[TakeoverManager] HideHUD: hid {_hiddenHotbarObjects.Count} hotbar icon GameObjects.");
                    }
                }
                catch (Exception ex3)
                {
                    TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] HideHUD hotbar icons: {ex3.Message}");
                }
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] HideHUD: {ex.Message}");
            }
        }

        // Re-entry path: everything we claimed is still claimed, so only the
        // hide itself needs re-applying (vanilla HUDManager lerps alphas back up
        // and re-activates hotbar icons on its own schedule).
        private void ReassertHiddenHUD()
        {
            try
            {
                _hudHold.Reassert(HudTransitionFade.Seconds);
                foreach (var go in _hiddenHotbarObjects)
                    HudSuppressionRegistry.SuppressObject(go, HudSuppressionHolders.MonitorTakeover);
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] ReassertHiddenHUD: {ex.Message}");
            }
        }

        private static HUDElement HudElementFor(CanvasGroup group)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return null;
            return Owns(hud.Inventory, group) ?? Owns(hud.Chat, group) ?? Owns(hud.PlayerInfo, group)
                ?? Owns(hud.Tooltips, group) ?? Owns(hud.InstabilityCounter, group) ?? Owns(hud.Clock, group)
                ?? Owns(hud.Compass, group);
        }

        private static HUDElement Owns(HUDElement element, CanvasGroup group) =>
            element != null && ReferenceEquals(element.canvasGroup, group) ? element : null;

        private static bool IsAncestorOrSelf(Transform potentialAncestor, Transform t)
        {
            for (Transform w = t; w != null; w = w.parent)
                if (w == potentialAncestor) return true;
            return false;
        }

        private static string GetTransformPath(Transform t)
        {
            if (t == null) return "<null>";
            var sb = new System.Text.StringBuilder(t.name);
            for (Transform p = t.parent; p != null; p = p.parent)
                sb.Insert(0, p.name + "/");
            return sb.ToString();
        }

        // An ancestor can already have been claimed by the HUD scan or a previous takeover.
        private void HideHUDAncestor(Transform t)
        {
            if (t == null) return;
            var existing = t.GetComponent<CanvasGroup>();
            if (existing != null)
            {
                if (_hudHold.IsClaimed(existing)) return;
                _hudHold.Claim(existing, HudElementFor(existing), HudTransitionFade.Seconds);
                TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] HideHUD: hid existing CanvasGroup on '{t.name}'.");
            }
            else
            {
                var cg = t.gameObject.AddComponent<CanvasGroup>();
                _hudHold.Claim(cg, HudElementFor(cg), HudTransitionFade.Seconds, added: true);
                TakeoverBootstrap.Log.LogInfo($"[TakeoverManager] HideHUD: added CanvasGroup to '{t.name}'.");
            }
        }

        // Unwinds unconditionally — not gated on HUDManager.Instance, because the
        // claims are direct component references and a takeover that ends across a
        // scene change must still hand every one of them back.
        private void RestoreHUD(bool immediate)
        {
            if (!_hudHidden
                && _hudHold.TrackedGroupCount == 0
                && _hiddenHotbarObjects.Count == 0)
                return;

            float fadeSeconds = immediate ? 0f : HudTransitionFade.Seconds;
            int groupsRestored = 0;
            int addedDestroyed = 0;
            int hotbarRestored = 0;
            try
            {
                groupsRestored = _hudHold.ReleaseAll(fadeSeconds);

                // Restore hotbar item-slot GameObjects to their original
                // activeSelf state (we toggled them off individually in HideHUD).
                foreach (var go in _hiddenHotbarObjects)
                {
                    if (HudSuppressionRegistry.ReleaseObject(go, HudSuppressionHolders.MonitorTakeover))
                        hotbarRestored++;
                }
                _hiddenHotbarObjects.Clear();
            }
            catch (Exception ex)
            {
                TakeoverBootstrap.Log.LogWarning($"[TakeoverManager] RestoreHUD: {ex.Message}");
            }
            finally
            {
                // Whatever the registry still holds is somebody else's claim, so
                // the takeover is out of the picture either way.
                groupsRestored += _hudHold.ReleaseAll(fadeSeconds);
                addedDestroyed = immediate ? _hudHold.DestroyAllNow() : _hudHold.Pump();
                HudSuppressionRegistry.ReleaseAllObjects(HudSuppressionHolders.MonitorTakeover);
                _hiddenHotbarObjects.Clear();
                _hudHidden = false;
            }

            TakeoverBootstrap.Log.LogInfo(
                $"[TakeoverManager] RestoreHUD: groups restored={groupsRestored}, " +
                $"added groups destroyed={addedDestroyed}, hotbar objects restored={hotbarRestored}, " +
                $"still suppressed by others: groups={HudSuppressionRegistry.SuppressedGroupCount}, " +
                $"objects={HudSuppressionRegistry.SuppressedObjectCount}.");
        }

        // ─────────────────────────────────────────────────────────────────────
        // Step 5 — Dialogue Typewriter
        // ─────────────────────────────────────────────────────────────────────

        private IEnumerator ShowDialogue(string passage)
        {
            _dialogueCanvasGO = new GameObject("Y4NGZ_DialogueCanvas");
            DontDestroyOnLoad(_dialogueCanvasGO);

            var canvas = _dialogueCanvasGO.AddComponent<Canvas>();
            canvas.renderMode  = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;

            var scaler = _dialogueCanvasGO.AddComponent<CanvasScaler>();
            scaler.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution  = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight   = 1f;

            _dialogueCanvasGO.AddComponent<GraphicRaycaster>();

            var textGO = new GameObject("Y4NGZ_DialogueText");
            textGO.transform.SetParent(_dialogueCanvasGO.transform, false);

            var tmp = textGO.AddComponent<TextMeshProUGUI>();
            tmp.fontSize           = 28f;
            tmp.color              = new Color(0f, 1f, 0.255f, 1f);   // #00FF41
            tmp.alignment          = TextAlignmentOptions.Bottom;
            tmp.enableWordWrapping  = true;
            tmp.richText            = false;
            tmp.overflowMode       = TextOverflowModes.Overflow;
            tmp.text               = "";
            AssignVanillaFont(tmp);

            var rect = tmp.rectTransform;
            rect.anchorMin = new Vector2(0.1f, 0.02f);
            rect.anchorMax = new Vector2(0.9f, 0.30f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            float charDelay = TakeoverBootstrap.CfgTypewriterSpeed.Value;

            // Typewriter tick sound — short procedural click for each character.
            // Fixed at 0.8 volume independent of mumble volume: tied to the mumble
            // (≤0.55 × mumble), the tick is swallowed by the degraded-speaker
            // mumble and atmospheric drone.
            var tickClip = TypewriterAudio.GetOrCreateTick();
            var tickGO   = new GameObject("Y4NGZ_TypewriterTick");
            tickGO.transform.SetParent(_dialogueCanvasGO.transform); // destroyed with canvas
            var tickSrc  = tickGO.AddComponent<AudioSource>();
            tickSrc.spatialBlend = 0f;
            tickSrc.volume       = 0.8f;
            tickSrc.playOnAwake  = false;

            string built = "";
            foreach (char c in passage)
            {
                if (tmp == null) yield break;
                built    += c;
                tmp.text  = built;
                if (!char.IsWhiteSpace(c))
                {
                    if (tickSrc != null)
                        tickSrc.PlayOneShot(tickClip);
                    yield return new WaitForSeconds(charDelay);
                }
            }

            // After the full passage is revealed, the text stays on screen for the
            // remainder of the takeover — no mid-sequence fade. RestoreAll() destroys
            // the canvas at the end of the sequence, so the dialogue and the sequence
            // end together rather than leaving dead air after a single passage fades.
            // The coroutine simply holds here until the canvas is destroyed externally.
            while (_dialogueCanvasGO != null)
                yield return null;
        }

        private IEnumerator RestoreLights()
        {
            StopCabinLightGlow();

            var snapshot = new List<(Light l, float curI, Color curC, float targI, Color targC)>();
            foreach (var (l, origI, origC) in _savedLights)
            {
                if (l != null)
                    snapshot.Add((l, l.intensity, l.color, origI, origC));
            }

            float duration = Y4NGZCompany.Core.TakeoverCabinLightCurve.RestoreRampSeconds;
            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                foreach (var (l, cI, cC, tI, tC) in snapshot)
                {
                    if (l == null) continue;
                    var sample = Y4NGZCompany.Core.TakeoverCabinLightCurve.EvaluateRestore(
                        cI, cC.r, cC.g, cC.b, tI, tC.r, tC.g, tC.b, elapsed);
                    l.intensity = sample.Intensity;
                    l.color = new Color(sample.R, sample.G, sample.B, tC.a);
                }
                yield return null;
            }
            foreach (var (l, _, _, tI, tC) in snapshot)
            {
                if (l != null) { l.intensity = tI; l.color = tC; }
            }
            _savedLights.Clear();
            _restoreLightsCoroutine = null;
        }

        private static void AssignVanillaFont(TextMeshProUGUI tmp)
        {
            try
            {
                if (HUDManager.Instance?.clockNumber?.font != null)
                {
                    tmp.font = HUDManager.Instance.clockNumber.font;
                    return;
                }
            }
            catch { /* harmless: the font search below runs instead */ }

            try
            {
                var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                foreach (var f in fonts)
                {
                    if (f.name.Contains("3270") || f.name.Contains("edunline") ||
                        f.name.Contains("EdgeOf") || f.name.Contains("Consolas"))
                    {
                        tmp.font = f;
                        return;
                    }
                }
            }
            catch { /* harmless: the dialogue keeps TextMeshPro's default font */ }
        }
    }
}
