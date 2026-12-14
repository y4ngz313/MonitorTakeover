// TakeoverSubmeshFilter.cs - Y4NGZMonitorTakeover
//
// Pure-BCL submesh slot eligibility for monitor takeover overrides and symmetric entry/exit
// CRT static (#2226 D1). Guarantees slot 0 metal monitor bezels (HDRP/Lit TerminalTex chassis)
// are never overridden and never painted with CRT static or video frames.

using System;

namespace Y4NGZCompany.Core
{
    internal static class TakeoverSubmeshFilter
    {
        /// <summary>
        /// Decides whether material slot <paramref name="slotIndex"/> of a monitor renderer with
        /// <paramref name="slotCount"/> slots belongs to a live screen submesh that the takeover
        /// should override.
        ///
        /// <para>On multi-submesh vanilla monitor meshes (<c>Cube.001</c>, <c>SingleScreen</c>,
        /// <c>Cube</c>), <c>slot 0</c> is the shared metal chassis/bezel (<c>HDRP/Lit</c>
        /// <c>TerminalTex</c>) while <c>slots 1+</c> are the <c>HDRP/Unlit</c> TV screens.
        /// Overriding or flashing <c>slot 0</c> blooms the metal monitor bezels white, so
        /// <c>slot 0</c> on multi-slot non-dedicated meshes and any non-power <c>HDRP/Lit</c>
        /// slot are strictly skipped.</para>
        /// </summary>
        internal static bool ShouldOverrideSlot(
            int slotIndex,
            int slotCount,
            string shaderName,
            bool dedicatedScreenMesh,
            bool isShipSystemsPowerMaterial)
        {
            if (slotIndex < 0 || slotIndex >= slotCount)
                return false;

            if (dedicatedScreenMesh || isShipSystemsPowerMaterial)
                return true;

            // On multi-slot vanilla monitor meshes, slot 0 is always the metal monitor bezel.
            if (slotCount > 1 && slotIndex == 0)
                return false;

            string shader = shaderName ?? string.Empty;
            if (shader.IndexOf("HDRP/Lit", StringComparison.Ordinal) >= 0)
                return false;

            return true;
        }

        /// <summary>
        /// True only when <paramref name="slotIndex"/> was marked overridden during
        /// <c>ApplyMonitorOverride</c>. Both entry/exit CRT static and <c>RestoreAll</c> gate
        /// every material write on this check so skipped bezel slots are never touched.
        /// </summary>
        internal static bool CanPaintOverriddenSlot(int slotIndex, bool[] overriddenSlots) =>
            overriddenSlots != null
            && slotIndex >= 0
            && slotIndex < overriddenSlots.Length
            && overriddenSlots[slotIndex];
    }
}
