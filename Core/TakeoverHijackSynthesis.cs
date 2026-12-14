// TakeoverHijackSynthesis.cs - Y4NGZMonitorTakeover
//
// Pure-BCL timing, spatial audio parameters, and deterministic procedural PCM / static-frame
// generators for the monitor takeover presentation (#2226 D1). Free of UnityEngine so all
// buffers, loop seams, carrier tones, and fade curves run identically in headless net8.0 tests
// and in the pre-primed runtime cache before t=0.

using System;

namespace Y4NGZCompany.Core
{
    internal static class TakeoverHijackSynthesis
    {
        internal const int SampleRate = 44100;

        /// <summary>Spatial blend anchored at the ship monitor bank (75% 3D localized, 25% cabin floor).</summary>
        internal const float SpatialBlend = 0.75f;
        internal const float SpatialMinDistance = 4.0f;
        internal const float SpatialMaxDistance = 24.0f;

        /// <summary>Symmetric CRT static burst duration on entry (t=0) and exit.</summary>
        internal const float EntryStaticSeconds = 0.25f;
        internal const float ExitStaticSeconds = 0.25f;
        internal const float StaticFrameStepSeconds = 0.05f;
        internal const int CachedStaticFrameCount = 5;
        internal const int StaticTextureWidth = 256;
        internal const int StaticTextureHeight = 256;

        /// <summary>Smooth audio volume fade-out duration when a takeover exits naturally.</summary>
        internal const float ExitAudioFadeSeconds = 0.35f;

        /// <summary>Built-in one-shot broadcast-hijack sting parameters.</summary>
        internal const string HijackStingClipName = "Y4NGZ_HijackSting";
        internal const float HijackStingDurationSeconds = 1.05f;
        internal const float HijackStingCarrierHz = 520f;
        internal const float HijackStingStartGlideHz = 780f;
        internal const float HijackStingVolume = 0.72f;

        /// <summary>Built-in seamless 55 Hz CRT hum loop parameters.</summary>
        internal const string CrtHumClipName = "Y4NGZ_CrtHum";
        internal const float CrtHumFundamentalHz = 55f;
        internal const float CrtHumHarmonicFifthHz = 82.5f;
        internal const float CrtHumSecondHarmonicHz = 110f;
        // 2.0s holds exact integer cycle counts for 55 Hz (110), 82.5 Hz (165), 110 Hz (220),
        // and the 0.5 Hz / 1.5 Hz breathing envelopes (1 and 3 cycles), eliminating loop clicks.
        internal const float CrtHumLoopDurationSeconds = 2.0f;
        internal const float CrtHumVolume = 0.48f;

        internal const string StaticBurstClipName = "Y4NGZ_Static";
        internal const float StaticBurstDurationSeconds = 0.25f;
        internal const float StaticBurstVolume = 0.35f;

        internal const string TypewriterTickClipName = "Y4NGZ_Tick";
        internal const float TypewriterTickDurationSeconds = 0.02f;

        /// <summary>
        /// Smooth monotonic exit fade multiplier from 1 at elapsed=0 to 0 at elapsed &gt;= duration.
        /// </summary>
        internal static float EvaluateExitFadeGain(float elapsedSeconds, float fadeDurationSeconds = ExitAudioFadeSeconds)
        {
            if (fadeDurationSeconds <= 0f)
                return 0f;
            if (elapsedSeconds <= 0f)
                return 1f;
            if (elapsedSeconds >= fadeDurationSeconds)
                return 0f;

            float t = elapsedSeconds / fadeDurationSeconds;
            float smooth = t * t * (3f - 2f * t);
            return 1f - smooth;
        }

        /// <summary>
        /// Synthesizes the one-shot broadcast-hijack sting: an initial CRT relay/degauss thump
        /// and static transient locking onto a warm 520 Hz analog broadcast carrier that decays
        /// cleanly to zero by 1.05 s.
        /// </summary>
        internal static float[] SynthesizeHijackStingSamples()
        {
            int samples = (int)(SampleRate * HijackStingDurationSeconds);
            var data = new float[samples];
            uint rng = 0x59344E47u;

            const float lpCoef = 0.088f; // ~650 Hz one-pole low-pass for relay static snap
            float lpState = 0f;
            double thumpPhase = 0.0;
            double carrierPhase = 0.0;
            double twoPi = 2.0 * Math.PI;

            int attackSamples = Math.Max(1, (int)(SampleRate * 0.006f));
            int carrierStartSample = (int)(SampleRate * 0.045f);
            int glideSamples = Math.Max(1, (int)(SampleRate * 0.095f));
            int decayStartSample = (int)(SampleRate * 0.56f);

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float seconds = (float)i / SampleRate;

                // 1) Initial CRT relay/degauss snap (0..0.20s)
                float white = NextSignedFloat(ref rng);
                lpState += lpCoef * (white - lpState);
                float snapEnv = (float)Math.Exp(-seconds * 15.0);
                float relaySnap = lpState * 1.45f * snapEnv;

                thumpPhase += 48.0 / SampleRate;
                float thumpEnv = (float)Math.Exp(-seconds * 13.0);
                float thump = (float)Math.Sin(thumpPhase * twoPi) * thumpEnv * 0.45f;

                // 2) Broadcast carrier lock-on (780 Hz -> 520 Hz glide, then steady 520 Hz chord)
                float carrier = 0f;
                if (i >= carrierStartSample)
                {
                    float glideT = Clamp01((float)(i - carrierStartSample) / glideSamples);
                    float glideEase = glideT * glideT * (3f - 2f * glideT);
                    float freq = HijackStingStartGlideHz + (HijackStingCarrierHz - HijackStingStartGlideHz) * glideEase;
                    carrierPhase += freq / SampleRate;

                    float fundamental = (float)Math.Sin(carrierPhase * twoPi) * 0.68f;
                    float subOctave = (float)Math.Sin(carrierPhase * Math.PI) * 0.18f;
                    float harmonic2 = (float)Math.Sin(carrierPhase * twoPi * 2.0) * 0.10f;
                    float rawCarrier = (float)Math.Tanh((fundamental + subOctave + harmonic2) * 1.15);

                    int carrierIn = Math.Max(1, (int)(SampleRate * 0.025f));
                    float inEnv = Clamp01((float)(i - carrierStartSample) / carrierIn);
                    float tailEnv = 1f;
                    if (i > decayStartSample)
                    {
                        float d = Clamp01((float)(i - decayStartSample) / Math.Max(1, samples - 1 - decayStartSample));
                        tailEnv = 0.5f * (1f + (float)Math.Cos(d * Math.PI));
                    }

                    carrier = rawCarrier * inEnv * tailEnv * 0.72f;
                }

                float masterAttack = i < attackSamples ? (float)i / attackSamples : 1f;
                float masterTail = i >= samples - 64 ? (float)(samples - 1 - i) / 64f : 1f;
                float sample = (relaySnap * 0.42f + thump + carrier) * masterAttack * masterTail;
                data[i] = Clamp(sample, -0.95f, 0.95f);
            }

            data[0] = 0f;
            data[samples - 1] = 0f;
            return data;
        }

        /// <summary>
        /// Synthesizes a seamless 2.0 s looping 55 Hz CRT hum bed with exact integer cycle counts
        /// and a circularly warmed low-pass phosphor hiss so loop wrap-around has zero click.
        /// </summary>
        internal static float[] SynthesizeCrtHumSamples()
        {
            int samples = (int)(SampleRate * CrtHumLoopDurationSeconds);
            var noise = new float[samples];
            uint rng = 0x43525435u;
            for (int i = 0; i < samples; i++)
                noise[i] = NextSignedFloat(ref rng);

            // Pre-warm the one-pole low-pass filter (~460 Hz) over the trailing quarter of the
            // periodic noise buffer so lpState at index 0 matches lpState exiting index samples-1.
            const float lpCoef = 0.0655f;
            float lpState = 0f;
            int warmStart = Math.Max(0, samples - (SampleRate / 2));
            for (int i = warmStart; i < samples; i++)
                lpState += lpCoef * (noise[i] - lpState);

            var data = new float[samples];
            double twoPi = 2.0 * Math.PI;
            for (int i = 0; i < samples; i++)
            {
                double u = (double)i / samples; // [0, 1) across exact 2.0 s loop

                // Exact integer cycles over 2.0 s: 110 (55 Hz), 165 (82.5 Hz), 220 (110 Hz)
                float hum55 = (float)Math.Sin(twoPi * 110.0 * u) * 0.56f;
                float fifth = (float)Math.Sin(twoPi * 165.0 * u) * 0.16f;
                float hum110 = (float)Math.Sin(twoPi * 220.0 * u) * 0.11f;

                lpState += lpCoef * (noise[i] - lpState);
                // 1 exact cycle (0.5 Hz) hiss breath across the 2.0 s loop
                float hissBreath = 0.14f + 0.06f * (float)Math.Sin(twoPi * 1.0 * u);
                float hiss = lpState * hissBreath;

                // 3 exact cycles (1.5 Hz) subtle CRT beam pulse across the 2.0 s loop
                float beamPulse = 0.88f + 0.12f * (float)Math.Sin(twoPi * 3.0 * u);
                float sample = (hum55 + fifth + hum110 + hiss) * beamPulse * 0.78f;
                data[i] = Clamp(sample, -0.90f, 0.90f);
            }

            return data;
        }

        /// <summary>
        /// Synthesizes the 0.25 s CRT static snow burst clip with smooth attack and cosine tail.
        /// </summary>
        internal static float[] SynthesizeStaticBurstSamples()
        {
            int samples = (int)(SampleRate * StaticBurstDurationSeconds);
            var data = new float[samples];
            uint rng = 0x534E4F57u;
            int attack = Math.Max(1, (int)(SampleRate * 0.008f));
            int tailStart = (int)(samples * 0.65f);
            float lpState = 0f;
            const float lpCoef = 0.42f;

            for (int i = 0; i < samples; i++)
            {
                float white = NextSignedFloat(ref rng);
                lpState += lpCoef * (white - lpState);
                float band = white * 0.55f + lpState * 0.45f;

                float env = i < attack ? (float)i / attack : 1f;
                if (i > tailStart)
                {
                    float d = Clamp01((float)(i - tailStart) / Math.Max(1, samples - 1 - tailStart));
                    env *= 0.5f * (1f + (float)Math.Cos(d * Math.PI));
                }

                data[i] = Clamp(band * env * 0.38f, -0.90f, 0.90f);
            }

            data[0] = 0f;
            data[samples - 1] = 0f;
            return data;
        }

        /// <summary>
        /// Synthesizes the 20 ms teletype character tick clip deterministically.
        /// </summary>
        internal static float[] SynthesizeTypewriterTickSamples()
        {
            int samples = (int)(SampleRate * TypewriterTickDurationSeconds);
            var data = new float[samples];
            uint rng = 0x5449434Bu;
            double twoPi = 2.0 * Math.PI;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float env = (float)Math.Exp(-t * 35.0);
                float tone = (float)Math.Sin(i * twoPi * 1200.0 / SampleRate);
                float noise = NextSignedFloat(ref rng);
                data[i] = Clamp((tone * 0.7f + noise * 0.3f) * env * 0.95f, -0.98f, 0.98f);
            }

            data[samples - 1] = 0f;
            return data;
        }

        /// <summary>
        /// Generates a crisp RGBA32 CRT phosphor-static frame buffer (4 bytes per pixel) with
        /// subtle scanline modulation and cool phosphor-teal tint so static frames match the cabin glow.
        /// </summary>
        internal static byte[] GenerateStaticPixelsRgba32(int width, int height, uint seed)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            uint rng = seed == 0u ? 0x9E3779B9u : seed;
            var bytes = new byte[width * height * 4];
            int offset = 0;

            for (int y = 0; y < height; y++)
            {
                // Subtle horizontal CRT scanline shading + occasional rolling sync bar
                float scanline = (y & 1) == 0 ? 1.0f : 0.76f;
                for (int x = 0; x < width; x++)
                {
                    rng ^= rng << 13;
                    rng ^= rng >> 17;
                    rng ^= rng << 5;

                    float lum = ((rng & 0xFFu) / 255f) * scanline;
                    // Subtle phosphor-teal CRT tint (no full-white bloom, crisp high-contrast grain)
                    byte r = (byte)ClampInt((int)(lum * 165f + 10f), 0, 255);
                    byte g = (byte)ClampInt((int)(lum * 228f + 18f), 0, 255);
                    byte b = (byte)ClampInt((int)(lum * 214f + 16f), 0, 255);

                    bytes[offset] = r;
                    bytes[offset + 1] = g;
                    bytes[offset + 2] = b;
                    bytes[offset + 3] = 255;
                    offset += 4;
                }
            }

            return bytes;
        }

        private static float NextSignedFloat(ref uint state)
        {
            if (state == 0u) state = 0x6D2B79F5u;
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return ((state & 0x00FFFFFFu) / 8388607.5f) - 1f;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    }
}
