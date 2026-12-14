// TypewriterAudio.cs — shared procedural typewriter tick, pre-cached for zero-hitch
// dialogue playback (#2226 D1).

using UnityEngine;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class TypewriterAudio
    {
        private static AudioClip _cachedTickClip;

        internal static bool IsPrePrimed => _cachedTickClip != null;

        internal static void EnsurePrePrimed()
        {
            if (_cachedTickClip != null)
                return;
            _cachedTickClip = CreateTick();
            _cachedTickClip.hideFlags = HideFlags.DontUnloadUnusedAsset;
        }

        internal static AudioClip GetOrCreateTick()
        {
            EnsurePrePrimed();
            return _cachedTickClip;
        }

        internal static void ReleasePrePrimedAssets()
        {
            if (_cachedTickClip != null)
                Object.Destroy(_cachedTickClip);
            _cachedTickClip = null;
        }

        // Short relay click — deterministic synthesis for teletype / CRT character ticks.
        internal static AudioClip CreateTick()
        {
            float[] data = TakeoverHijackSynthesis.SynthesizeTypewriterTickSamples();
            var clip = AudioClip.Create(TakeoverHijackSynthesis.TypewriterTickClipName, data.Length, 1, TakeoverHijackSynthesis.SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
