using System;
using Y4NGZCompany.Experience.UITheme;
using Y4NGZCore.Modules;

namespace Y4NGZCompany.Bootstrap
{
    internal static class TakeoverHudSettingsRows
    {
        private const string CapabilityId = "y4ngz.ui.hud-settings";

        internal static void Initialize()
        {
            ModuleCapabilityRegistry.CapabilityRegistered -= OnCapabilityRegistered;
            ModuleCapabilityRegistry.CapabilityRegistered += OnCapabilityRegistered;
            Register();
        }

        internal static void Shutdown()
        {
            ModuleCapabilityRegistry.CapabilityRegistered -= OnCapabilityRegistered;
        }

        private static void OnCapabilityRegistered(string id)
        {
            if (string.Equals(id, CapabilityId, StringComparison.OrdinalIgnoreCase))
                Register();
        }

        private static void Register()
        {
            if (!ModuleCapabilityRegistry.TryGet<IHudSettingsHost>(CapabilityId, out var host))
                return;

            var entry = TakeoverBootstrap.CfgHideHUD;
            // #1882: joins the host's shared Hide HUD section (a Core const, inlined here, so an older Core runs it too).
            host.Register(HudSettingsSections.HideHud, new HudSettingsToggle(
                "y4ngz.takeover.hide-hud", "During takeover",
                "Hide player HUD elements during the monitor takeover.", (bool)entry.DefaultValue,
                () => entry.Value, value => entry.Value = value));
        }
    }
}
