// CRTStatic.cs — shared CRT channel-change frame and audio generators, plus the
// pre-primed runtime cache (#2226 D1) so monitor takeover entry/exit transitions and
// procedural audio clips incur zero main-thread sample synthesis or Texture2D allocation at t=0.

using UnityEngine;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class CRTStatic
    {
        private static AudioClip _cachedHijackStingClip;
        private static AudioClip _cachedCrtHumClip;
        private static AudioClip _cachedBurstClip;
        private static Texture2D[] _cachedStaticFrames;

        /// <summary>True when all procedural takeover clips and static Texture2D frames are resident in memory.</summary>
        internal static bool IsPrePrimed
        {
            get
            {
                if (_cachedHijackStingClip == null || _cachedCrtHumClip == null || _cachedBurstClip == null)
                    return false;
                if (!TypewriterAudio.IsPrePrimed)
                    return false;
                if (_cachedStaticFrames == null || _cachedStaticFrames.Length < TakeoverHijackSynthesis.CachedStaticFrameCount)
                    return false;
                for (int i = 0; i < _cachedStaticFrames.Length; i++)
                {
                    if (_cachedStaticFrames[i] == null)
                        return false;
                }
                return true;
            }
        }

        /// <summary>
        /// Pre-synthesizes and caches all procedural takeover AudioClips (hijack sting, 55 Hz CRT hum,
        /// static burst, typewriter tick) and CRT static Texture2D frames before t=0. Idempotent.
        /// </summary>
        internal static void EnsurePrePrimed()
        {
            if (_cachedHijackStingClip == null)
            {
                float[] samples = TakeoverHijackSynthesis.SynthesizeHijackStingSamples();
                _cachedHijackStingClip = CreateClipFromSamples(TakeoverHijackSynthesis.HijackStingClipName, samples);
            }

            if (_cachedCrtHumClip == null)
            {
                float[] samples = TakeoverHijackSynthesis.SynthesizeCrtHumSamples();
                _cachedCrtHumClip = CreateClipFromSamples(TakeoverHijackSynthesis.CrtHumClipName, samples);
            }

            if (_cachedBurstClip == null)
            {
                float[] samples = TakeoverHijackSynthesis.SynthesizeStaticBurstSamples();
                _cachedBurstClip = CreateClipFromSamples(TakeoverHijackSynthesis.StaticBurstClipName, samples);
            }

            TypewriterAudio.EnsurePrePrimed();

            if (_cachedStaticFrames == null || _cachedStaticFrames.Length != TakeoverHijackSynthesis.CachedStaticFrameCount)
                _cachedStaticFrames = new Texture2D[TakeoverHijackSynthesis.CachedStaticFrameCount];

            for (int i = 0; i < _cachedStaticFrames.Length; i++)
            {
                if (_cachedStaticFrames[i] != null)
                    continue;

                Texture2D tex = CreatePhosphorStaticTexture(
                    TakeoverHijackSynthesis.StaticTextureWidth,
                    TakeoverHijackSynthesis.StaticTextureHeight,
                    seed: 0x43525401u + (uint)(i * 7919));
                tex.name = $"Y4NGZ_CachedStatic_{i}";
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                _cachedStaticFrames[i] = tex;
            }
        }

        internal static AudioClip GetHijackStingClip()
        {
            EnsurePrePrimed();
            return _cachedHijackStingClip;
        }

        internal static AudioClip GetCrtHumClip()
        {
            EnsurePrePrimed();
            return _cachedCrtHumClip;
        }

        internal static AudioClip GetBurstClip()
        {
            EnsurePrePrimed();
            return _cachedBurstClip;
        }

        internal static Texture2D GetStaticFrame(int index)
        {
            EnsurePrePrimed();
            if (_cachedStaticFrames == null || _cachedStaticFrames.Length == 0)
                return null;
            int slot = ((index % _cachedStaticFrames.Length) + _cachedStaticFrames.Length) % _cachedStaticFrames.Length;
            return _cachedStaticFrames[slot];
        }

        internal static int CachedStaticFrameCount =>
            _cachedStaticFrames != null ? _cachedStaticFrames.Length : 0;

        /// <summary>Releases all cached procedural AudioClips and Texture2D frames on plugin teardown.</summary>
        internal static void ReleasePrePrimedAssets()
        {
            DestroyObject(ref _cachedHijackStingClip);
            DestroyObject(ref _cachedCrtHumClip);
            DestroyObject(ref _cachedBurstClip);
            TypewriterAudio.ReleasePrePrimedAssets();

            if (_cachedStaticFrames != null)
            {
                for (int i = 0; i < _cachedStaticFrames.Length; i++)
                    DestroyObject(ref _cachedStaticFrames[i]);
                _cachedStaticFrames = null;
            }
        }

        internal static Texture2D CreateSolidTexture(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        internal static Texture2D CreateNoiseTexture(int width, int height)
        {
            return CreatePhosphorStaticTexture(width, height, (uint)(Time.frameCount * 2654435761u + 0x9E3779B9u));
        }

        // Short CRT snow burst — used directly by QuotaUnlockAnnouncement's own ceremony instance cache.
        internal static AudioClip CreateBurstClip()
        {
            float[] data = TakeoverHijackSynthesis.SynthesizeStaticBurstSamples();
            var clip = AudioClip.Create(TakeoverHijackSynthesis.StaticBurstClipName, data.Length, 1, TakeoverHijackSynthesis.SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static Texture2D CreatePhosphorStaticTexture(int width, int height, uint seed)
        {
            byte[] raw = TakeoverHijackSynthesis.GenerateStaticPixelsRgba32(width, height, seed);
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.LoadRawTextureData(raw);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        private static AudioClip CreateClipFromSamples(string name, float[] samples)
        {
            var clip = AudioClip.Create(name, samples.Length, 1, TakeoverHijackSynthesis.SampleRate, false);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData(samples, 0);
            return clip;
        }

        private static void DestroyObject<T>(ref T obj) where T : Object
        {
            if (obj != null)
                Object.Destroy(obj);
            obj = null;
        }
    }
}
