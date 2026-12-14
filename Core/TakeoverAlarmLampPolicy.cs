using System;

namespace Y4NGZCompany.Core
{
    /// <summary>What one LateUpdate writes to the ship's four red alarm lamps during a takeover (#2226 D1).</summary>
    internal enum TakeoverAlarmLampAction
    {
        /// <summary>Nothing: no lamps cached, or takeover is inactive and holds no lamps.</summary>
        None,

        /// <summary>Keep every cached red alarm lamp strictly OFF for this frame while the takeover runs.</summary>
        KeepOff,

        /// <summary>The takeover ended: keep the lamps dark and restore their resting intensity.</summary>
        EndKeepOff,

        /// <summary>The ship animator's own <c>AlarmRinging</c> is active at takeover end: release without writing.</summary>
        EndWithoutWrite,

        /// <summary>A lamp or the ship was destroyed: drop the cache without writing.</summary>
        Drop,
    }

    /// <summary>
    /// The ship's four red alarm lamps while a monitor takeover runs (#2226 D1, revising #1955 D32):
    /// all red alarm lamps stay strictly OFF throughout the takeover so red emergency lamps never
    /// clash with the phosphor-teal CRT cabin glow. Free of Unity types so headless suites test the
    /// exact state machine <c>TakeoverManager.AlarmLamps.cs</c> executes in <c>LateUpdate</c>.
    /// </summary>
    internal static class TakeoverAlarmLampPolicy
    {
        internal const int LampCount = 4;

        /// <summary>The four red alarm lamps by path under the ship animator's object (HangarShip).</summary>
        internal static readonly string[] LampPaths =
        {
            "ShipModels2b/Light/RedLight",
            "ShipModels2b/Light (1)/RedLight",
            "ShipModels2b/Light (2)/RedLight",
            "ShipModels2b/Light (3)/RedLight",
        };

        /// <summary>True when a transform/object name identifies one of the ship's red alarm lamps.</summary>
        internal static bool IsRedAlarmLampName(string name) =>
            !string.IsNullOrEmpty(name)
            && string.Equals(name, "RedLight", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Tracks the takeover's hold keeping the ship's red alarm lamps OFF across frames.
    /// </summary>
    internal sealed class TakeoverAlarmLampState
    {
        /// <summary>At least one red alarm lamp is cached and none has been destroyed since lookup.</summary>
        internal bool HasLamps { get; private set; }

        /// <summary>The takeover is actively holding the cached red alarm lamps OFF.</summary>
        internal bool HeldOff { get; private set; }

        /// <summary> Red lamps are never lit by a takeover (#2226 D1); always false. </summary>
        internal bool Lit => false;

        /// <summary>
        /// Records a takeover lookup that found <paramref name="lampsFound"/> red alarm lamps.
        /// Even on a modded ship missing one housing, every found red alarm lamp is still kept OFF.
        /// </summary>
        internal void Lookup(int lampsFound)
        {
            HasLamps = lampsFound > 0;
            HeldOff &= HasLamps;
        }

        /// <summary>
        /// Evaluates one <c>LateUpdate</c> (after the ship animator). While <paramref name="takeoverActive"/>
        /// is true and the manager is alive, every cached red alarm lamp is forced OFF; when the
        /// takeover ends or the manager is destroyed, the hold releases cleanly.
        /// </summary>
        internal TakeoverAlarmLampAction Frame(
            bool takeoverActive,
            bool lampDestroyed,
            bool gameAlarmRinging,
            bool managerDestroyed)
        {
            if (!HasLamps)
                return TakeoverAlarmLampAction.None;

            if (lampDestroyed)
            {
                HasLamps = false;
                HeldOff = false;
                return TakeoverAlarmLampAction.Drop;
            }

            if (takeoverActive && !managerDestroyed)
            {
                HeldOff = true;
                return TakeoverAlarmLampAction.KeepOff;
            }

            if (!HeldOff)
                return TakeoverAlarmLampAction.None;

            HeldOff = false;
            return gameAlarmRinging
                ? TakeoverAlarmLampAction.EndWithoutWrite
                : TakeoverAlarmLampAction.EndKeepOff;
        }
    }
}
