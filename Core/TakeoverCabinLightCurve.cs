// TakeoverCabinLightCurve.cs - Y4NGZMonitorTakeover
//
// Pure-BCL continuous phosphor-teal CRT cabin lighting curve and restore ramp (#2226 D1).
// Replaces the 3 Hz square-wave neon-green strobe with a smooth C1-continuous sine + 1D
// Perlin/Hermite gradient-noise phosphor-teal glow, and smoothly restores original light states.

using System;

namespace Y4NGZCompany.Core
{
    internal readonly struct TakeoverLightSample
    {
        internal readonly float Intensity;
        internal readonly float R;
        internal readonly float G;
        internal readonly float B;

        internal TakeoverLightSample(float intensity, float r, float g, float b)
        {
            Intensity = intensity;
            R = r;
            G = g;
            B = b;
        }
    }

    internal static class TakeoverCabinLightCurve
    {
        internal const float DimRampSeconds = 0.85f;
        internal const float RestoreRampSeconds = 0.85f;

        // Soft phosphor-teal CRT palette (balanced cyan-teal green/blue, never harsh neon-lime).
        internal const float TealTroughR = 0.08f;
        internal const float TealTroughG = 0.72f;
        internal const float TealTroughB = 0.66f;

        internal const float TealCrestR = 0.17f;
        internal const float TealCrestG = 0.90f;
        internal const float TealCrestB = 0.80f;

        // Maximum intensity breathing amplitude (+/- 26% around the configured dim intensity).
        internal const float IntensityWaveDepth = 0.26f;

        /// <summary>
        /// Smooth C1-continuous modulation wave in [-1, 1], combining slow breathing sines
        /// with 1D cubic-Hermite Perlin gradient noise for subtle organic CRT phosphor shimmer.
        /// </summary>
        internal static float EvaluateWave(float elapsedSeconds)
        {
            float t = elapsedSeconds < 0f ? 0f : elapsedSeconds;
            double twoPi = 2.0 * Math.PI;

            float slowBreath = (float)Math.Sin(t * twoPi * 0.42);
            float secondaryDrift = (float)Math.Sin(t * twoPi * 1.07 + 0.85);
            float perlinShimmer = SmoothGradientNoise1D(t * 2.15f);

            float combined = slowBreath * 0.55f + secondaryDrift * 0.25f + perlinShimmer * 0.20f;
            return Clamp(combined, -1f, 1f);
        }

        /// <summary>
        /// Evaluates one cabin light's intensity and RGB at <paramref name="elapsedSeconds"/>
        /// after takeover start. At t=0 returns the exact original light state; over
        /// <see cref="DimRampSeconds"/> smoothly settles into the phosphor-teal CRT glow.
        /// </summary>
        internal static TakeoverLightSample EvaluateGlow(
            float origIntensity,
            float origR,
            float origG,
            float origB,
            float dimFraction,
            float elapsedSeconds)
        {
            float t = elapsedSeconds < 0f ? 0f : elapsedSeconds;
            float ramp = SmoothStep01(t / DimRampSeconds);
            float clampedDim = Clamp01(dimFraction);

            float wave = EvaluateWave(t);
            float u = 0.5f + 0.5f * wave;

            float targetFactor = clampedDim * (1f + IntensityWaveDepth * wave);
            float targetIntensity = origIntensity * (targetFactor < 0f ? 0f : targetFactor);

            float tealR = Lerp(TealTroughR, TealCrestR, u);
            float tealG = Lerp(TealTroughG, TealCrestG, u);
            float tealB = Lerp(TealTroughB, TealCrestB, u);

            float intensity = Lerp(origIntensity, targetIntensity, ramp);
            float r = Lerp(origR, tealR, ramp);
            float g = Lerp(origG, tealG, ramp);
            float b = Lerp(origB, tealB, ramp);

            return new TakeoverLightSample(intensity, Clamp01(r), Clamp01(g), Clamp01(b));
        }

        /// <summary>
        /// Evaluates one cabin light's smooth restore from its exit-start snapshot back to its
        /// original state over <see cref="RestoreRampSeconds"/>.
        /// </summary>
        internal static TakeoverLightSample EvaluateRestore(
            float startIntensity,
            float startR,
            float startG,
            float startB,
            float origIntensity,
            float origR,
            float origG,
            float origB,
            float elapsedSeconds)
        {
            if (elapsedSeconds >= RestoreRampSeconds)
                return new TakeoverLightSample(origIntensity, origR, origG, origB);

            float s = SmoothStep01(elapsedSeconds / RestoreRampSeconds);
            return new TakeoverLightSample(
                Lerp(startIntensity, origIntensity, s),
                Lerp(startR, origR, s),
                Lerp(startG, origG, s),
                Lerp(startB, origB, s));
        }

        // 1D Perlin gradient noise with quintic C2 fade (6t^5 - 15t^4 + 10t^3), bounded in [-1, 1].
        private static float SmoothGradientNoise1D(float x)
        {
            int i0 = (int)Math.Floor(x);
            int i1 = i0 + 1;
            float fx = x - i0;
            float fade = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);

            float g0 = Gradient1D(i0) * fx;
            float g1 = Gradient1D(i1) * (fx - 1f);
            // Max theoretical amplitude of 1D gradient noise with |g|<=1 is 0.5; * 2 normalizes to [-1, 1].
            return Clamp(Lerp(g0, g1, fade) * 2f, -1f, 1f);
        }

        private static float Gradient1D(int lattice)
        {
            uint h = (uint)lattice * 0x9E3779B9u;
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return ((h & 0xFFFFu) / 32767.5f) - 1f;
        }

        private static float SmoothStep01(float x)
        {
            float c = Clamp01(x);
            return c * c * (3f - 2f * c);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;
        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    }
}
