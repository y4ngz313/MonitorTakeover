using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// The monitor material writes the takeover's screen paint, CRT frames and restore share.
    /// Each method writes exactly what its arguments say; callers keep their own null checks.
    /// </summary>
    internal static class TakeoverScreenPaint
    {
        /// <summary>Writes <paramref name="texture"/> to the main texture and to each HDRP colour map the material has.</summary>
        internal static void SetTextures(Material m, Texture texture) =>
            SetTextures(m, texture, texture, texture, texture);

        /// <summary>
        /// Writes the main texture, then <c>_BaseColorMap</c>, <c>_UnlitColorMap</c> and
        /// <c>_EmissiveColorMap</c>, each only where the shader has it.
        /// </summary>
        internal static void SetTextures(Material m, Texture main, Texture baseColor, Texture unlitColor, Texture emissive)
        {
            try { m.mainTexture = main; } catch { /* harmless: a shader without a main texture; the maps below are still written */ }
            if (m.HasProperty("_BaseColorMap"))     m.SetTexture("_BaseColorMap", baseColor);
            if (m.HasProperty("_UnlitColorMap"))    m.SetTexture("_UnlitColorMap", unlitColor);
            if (m.HasProperty("_EmissiveColorMap")) m.SetTexture("_EmissiveColorMap", emissive);
        }

        /// <summary>
        /// Writes <c>_EmissiveColor</c> where the shader has it, then turns the <c>_EMISSION</c>
        /// and <c>_EMISSIVE_COLOR_MAP</c> keywords on or off.
        /// </summary>
        internal static void SetEmission(Material m, Color emissiveColor, bool emission, bool emissiveMap)
        {
            if (m.HasProperty("_EmissiveColor")) m.SetColor("_EmissiveColor", emissiveColor);
            if (emission) m.EnableKeyword("_EMISSION"); else m.DisableKeyword("_EMISSION");
            if (emissiveMap) m.EnableKeyword("_EMISSIVE_COLOR_MAP"); else m.DisableKeyword("_EMISSIVE_COLOR_MAP");
        }
    }
}
