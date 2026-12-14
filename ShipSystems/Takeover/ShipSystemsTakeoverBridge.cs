// Hands the monitor wall to the takeover and gives it back through Core's
// ShipSystemsServices external-monitor-takeover calls. Core registers the sink behind them
// (ShipPresentationScopes, under ModuleCapabilities.ExternalMonitorTakeover), so the scope is
// held in Core, and Ship Systems' power visuals, when installed, defer while it is.

using UnityEngine;
using Y4NGZCore.Modules.ShipSystems;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal static class ShipSystemsTakeoverBridge
    {
        private static bool _takeoverActive;

        /// <summary>
        /// Tells the ship's own monitor content to stand down and hands it the texture the
        /// takeover is painting. Idempotent while a takeover is running.
        ///
        /// <para>The <c>_takeoverActive</c> latch is this side's, not the sink's: it is what
        /// makes <see cref="EndExternalMonitorTakeover"/> safe to call from every teardown path
        /// including the ones that never started a takeover.</para>
        /// </summary>
        internal static void BeginExternalMonitorTakeover(Texture takeoverTexture)
        {
            if (_takeoverActive) return;
            _takeoverActive = true;
            ShipSystemsServices.BeginExternalMonitorTakeover(takeoverTexture);
        }

        internal static void UpdateExternalMonitorTakeoverTexture(Texture takeoverTexture)
        {
            if (!_takeoverActive || takeoverTexture == null) return;
            ShipSystemsServices.UpdateExternalMonitorTakeoverTexture(takeoverTexture);
        }

        internal static void EndExternalMonitorTakeover()
        {
            if (!_takeoverActive) return;
            _takeoverActive = false;
            ShipSystemsServices.EndExternalMonitorTakeover();
        }
    }
}
