using System;
using UnityEngine;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal partial class TakeoverManager : MonoBehaviour
    {
        // ─────────────────────────────────────────────────────────────────────
        // Red alarm lamps (#2226 D1 — kept strictly OFF throughout takeover)
        // ─────────────────────────────────────────────────────────────────────

        // The ship's four RedLight lamps stay OFF for the entire takeover so red emergency lamps
        // never clash with the phosphor-teal CRT cabin glow. The ship animator's AlarmRinging bool
        // is only read, never written.
        private static readonly int AlarmRingingHash = Animator.StringToHash("AlarmRinging");

        private readonly Light[] _alarmLamps = new Light[TakeoverAlarmLampPolicy.LampCount];
        private readonly float[] _alarmLampIntensity = new float[TakeoverAlarmLampPolicy.LampCount];
        private readonly TakeoverAlarmLampState _alarmLampState = new TakeoverAlarmLampState();
        private Animator _alarmLampAnimator;
        private bool _alarmLampAnimatorRings;

        // Locates the four red alarm lamps before cabin lights are snapshotted so cabin-light
        // dimming excludes them and LateUpdate keeps them strictly OFF throughout the takeover.
        private void FindAlarmLamps()
        {
            StartOfRound sor = StartOfRound.Instance;
            Animator animator = sor != null ? sor.shipAnimator : null;
            Transform ship = animator != null ? animator.transform : null;
            if (ship == null)
            {
                GameObject shipGo = GameObject.Find("Environment/HangarShip") ?? GameObject.Find("HangarShip");
                if (shipGo != null)
                {
                    ship = shipGo.transform;
                    if (animator == null)
                        animator = shipGo.GetComponent<Animator>();
                }
            }

            bool heldOff = _alarmLampState.HeldOff;
            int found = 0;
            for (int i = 0; i < _alarmLamps.Length; i++)
            {
                string path = TakeoverAlarmLampPolicy.LampPaths[i];
                Transform lampTransform = ship != null ? ship.Find(path) : null;
                Light lamp = lampTransform != null ? lampTransform.GetComponent<Light>() : null;
                if (lamp != null)
                {
                    if (!heldOff || lamp != _alarmLamps[i])
                        _alarmLampIntensity[i] = lamp.intensity;
                    lamp.enabled = false;
                    found++;
                }
                _alarmLamps[i] = lamp;
            }

            _alarmLampAnimator = animator;
            _alarmLampAnimatorRings = false;
            if (animator != null)
            {
                foreach (AnimatorControllerParameter parameter in animator.parameters)
                {
                    if (parameter.nameHash == AlarmRingingHash && parameter.type == AnimatorControllerParameterType.Bool)
                    {
                        _alarmLampAnimatorRings = true;
                        break;
                    }
                }
            }

            _alarmLampState.Lookup(found);

            string shipName = ship != null ? ship.name : "HangarShip (missing)";
            TakeoverBootstrap.Log?.LogDebug(
                $"[TakeoverManager] Red alarm lamps: {found} of {_alarmLamps.Length} cached under {shipName} and held OFF.");
        }

        // Excludes red alarm lamps from cabin-light dimming and restoration, both by cached
        // reference and by canonical RedLight object name.
        private bool IsAlarmLamp(Light light)
        {
            if (light == null)
                return false;

            for (int i = 0; i < _alarmLamps.Length; i++)
            {
                if (_alarmLamps[i] == light)
                    return true;
            }

            return TakeoverAlarmLampPolicy.IsRedAlarmLampName(light.gameObject.name);
        }

        // Enforces red alarm lamps staying OFF after Animator evaluation in LateUpdate.
        private void UpdateAlarmLamps(bool managerDestroyed)
        {
            if (!_alarmLampState.HasLamps)
                return;

            bool anyAlive = false;
            for (int i = 0; i < _alarmLamps.Length; i++)
            {
                if (_alarmLamps[i] != null)
                {
                    anyAlive = true;
                    break;
                }
            }
            bool lampDestroyed = !anyAlive || (_alarmLampAnimator == null && StartOfRound.Instance == null);

            bool gameAlarmRinging = !lampDestroyed
                && _alarmLampAnimator != null
                && _alarmLampAnimatorRings
                && _alarmLampAnimator.isActiveAndEnabled
                && _alarmLampAnimator.GetBool(AlarmRingingHash);

            switch (_alarmLampState.Frame(_takeoverActive, lampDestroyed, gameAlarmRinging, managerDestroyed))
            {
                case TakeoverAlarmLampAction.KeepOff:
                    for (int i = 0; i < _alarmLamps.Length; i++)
                    {
                        if (_alarmLamps[i] != null)
                            _alarmLamps[i].enabled = false;
                    }
                    break;

                case TakeoverAlarmLampAction.EndKeepOff:
                    for (int i = 0; i < _alarmLamps.Length; i++)
                    {
                        if (_alarmLamps[i] == null) continue;
                        _alarmLamps[i].enabled = false;
                        _alarmLamps[i].intensity = _alarmLampIntensity[i];
                    }
                    break;

                case TakeoverAlarmLampAction.Drop:
                    Array.Clear(_alarmLamps, 0, _alarmLamps.Length);
                    _alarmLampAnimator = null;
                    break;
            }
        }
    }
}
