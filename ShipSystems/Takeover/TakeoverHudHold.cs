using System;
using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.Experience.UITheme;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    internal sealed class TakeoverHudHold
    {
        private struct GroupClaim
        {
            internal CanvasGroup Group;
            internal HUDElement Element;
            internal bool Added;
            internal bool Held;
        }

        private readonly List<GroupClaim> _groups = new List<GroupClaim>();
        private readonly Action<CanvasGroup> _destroy;

        internal TakeoverHudHold(Action<CanvasGroup> destroy)
        {
            _destroy = destroy ?? throw new ArgumentNullException(nameof(destroy));
        }

        internal int TrackedGroupCount => _groups.Count;

        internal int ClaimedGroupCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _groups.Count; i++)
                    if (_groups[i].Held)
                        count++;
                return count;
            }
        }

        internal int AddedGroupCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _groups.Count; i++)
                    if (_groups[i].Added)
                        count++;
                return count;
            }
        }

        internal bool IsClaimed(CanvasGroup group)
        {
            int index = IndexOf(group);
            return index >= 0 && _groups[index].Held;
        }

        internal void Claim(CanvasGroup group, HUDElement element, float fadeSeconds, bool added = false)
        {
            if (group == null)
                return;

            int index = IndexOf(group);
            GroupClaim claim = index >= 0 ? _groups[index] : new GroupClaim { Group = group };
            if (element != null)
                claim.Element = element;
            claim.Added |= added;
            claim.Held = true;
            if (index >= 0)
                _groups[index] = claim;
            else
                _groups.Add(claim);

            Suppress(claim, fadeSeconds);
        }

        internal void Reassert(float fadeSeconds)
        {
            for (int i = 0; i < _groups.Count; i++)
            {
                GroupClaim claim = _groups[i];
                if (claim.Held)
                    Suppress(claim, fadeSeconds);
            }
        }

        internal int ReleaseAll(float fadeSeconds)
        {
            int restored = 0;
            for (int i = 0; i < _groups.Count; i++)
            {
                GroupClaim claim = _groups[i];
                if (!claim.Held)
                    continue;
                if (!CanFade(claim)
                    && HudSuppressionRegistry.Release(claim.Group, HudSuppressionHolders.MonitorTakeover))
                    restored++;
                claim.Held = false;
                _groups[i] = claim;
            }

            // Element groups are already released; fade the others and sweep dead components.
            return restored + HudSuppressionRegistry.ReleaseAll(HudSuppressionHolders.MonitorTakeover, fadeSeconds);
        }

        internal int Pump()
        {
            int destroyed = 0;
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                GroupClaim claim = _groups[i];
                if (claim.Group == null)
                {
                    _groups.RemoveAt(i);
                    continue;
                }
                if (claim.Held || HudSuppressionRegistry.IsSuppressed(claim.Group)
                    || HudSuppressionRegistry.IsFadingIn(claim.Group))
                    continue;

                _groups.RemoveAt(i);
                if (claim.Added)
                {
                    _destroy(claim.Group);
                    destroyed++;
                }
            }
            return destroyed;
        }

        internal int DestroyAllNow(bool teardown = false)
        {
            ReleaseAll(0f);
            for (int i = 0; i < _groups.Count; i++)
            {
                GroupClaim claim = _groups[i];
                if (!HudSuppressionRegistry.IsFadingIn(claim.Group))
                    continue;

                // A forced exit can arrive after a timed release. Reclaim its snapshot to
                // finish the hand-back instantly; a plain Release cannot stop an unheld fade.
                Suppress(claim, 0f);
                HudSuppressionRegistry.Release(claim.Group, HudSuppressionHolders.MonitorTakeover);
            }

            int destroyed = Pump();
            // No pump survives teardown. Leave another holder's component intact; its
            // eventual restore is safe even if that temporary CanvasGroup remains attached.
            if (teardown)
                _groups.Clear();
            return destroyed;
        }

        // Core follow-up: use timed element-backed holds once Core owns held-target writer tracking.
        private static bool CanFade(GroupClaim claim) => claim.Element == null;

        private static void Suppress(GroupClaim claim, float fadeSeconds)
        {
            if (CanFade(claim))
                HudSuppressionRegistry.Suppress(claim.Group, HudSuppressionHolders.MonitorTakeover, null, fadeSeconds);
            else
                HudSuppressionRegistry.Suppress(claim.Group, HudSuppressionHolders.MonitorTakeover);
        }

        private int IndexOf(CanvasGroup group)
        {
            for (int i = 0; i < _groups.Count; i++)
                if (ReferenceEquals(_groups[i].Group, group))
                    return i;
            return -1;
        }
    }
}
