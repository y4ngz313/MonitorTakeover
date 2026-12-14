using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>
    /// #1741: which completed quota this peer's takeover flag belongs to, and what the host
    /// still owes for a quota whose takeover is turned off. Unity-free so the off-engine
    /// harnesses can drive it; every write to <see cref="QuotaTakeoverHandoff.QuotaJustCompleted"/>
    /// that depends on the per-quota decision goes through here.
    ///
    /// <para><b>Host.</b> The decision is the one the host records in that quota's payload
    /// (<c>QuotaProgressionRegistry.ShouldPlayTakeover</c>), so a quota whose <c>Mode</c> has no
    /// takeover never keeps the flag armed. It is recorded as
    /// ceremony-only instead, and the ceremony runs at orbit where the takeover would have
    /// started. At orbit the host acts on this state alone and never re-reads config; when no
    /// payload holds a decision for the quota it owes, the registry decides then, and this state
    /// moves to match before the host reads it.</para>
    ///
    /// <para><b>Client.</b> Every completion arms the flag provisionally: a payload the client
    /// already holds may predate this completion (a re-forced quota number, a fragmented
    /// payload overtaking the RPC), so it decides nothing. Only the host's decision for that
    /// quota received after the arm counts: a false clears the arm, a true confirms it. An
    /// unconfirmed arm reaching orbit waits for the decision instead of starting, and the host's
    /// own orbit step re-sends that decision. The wait ends on the decision (true starts, false
    /// drops), on the host's ceremony announcement for that quota, or when the ship next leaves,
    /// so an unknown decision never starts a takeover and a late one never starts a stale
    /// takeover.</para>
    ///
    /// <para>Per-peer, never networked, and reset on the same disconnect / save-reset path as
    /// the rollover dedup.</para>
    /// </summary>
    internal static class QuotaPresentationGate
    {
        private static bool _hasArmedQuota;
        private static int _armedQuota;
        // Client: the host's true decision for the armed quota arrived after the arm.
        private static bool _armedConfirmed;
        private static bool _hasCeremonyOnlyQuota;
        private static int _ceremonyOnlyQuota;
        private static bool _hasHostTakeoverQuota;
        private static int _hostTakeoverQuota;
        // Client: an unconfirmed arm reached orbit and waits for the host's decision.
        private static bool _hasAwaitingQuota;
        private static int _awaitingQuota;
        private static bool _awaitingSkipOrbitDelay;

        /// <summary>Host: a completed quota whose takeover was skipped still owes its ceremony.</summary>
        internal static bool HasCeremonyOnlyPending => _hasCeremonyOnlyQuota;

        /// <summary>
        /// One rollover (or debug completion) for <paramref name="completedQuota"/>. Arms the
        /// takeover flag when <paramref name="playTakeover"/>; otherwise clears it and, on the
        /// host, owes the ceremony instead. A newer completion supersedes anything older, an
        /// orbit wait included. A host's arm is its own decision; a client's waits for the host's.
        /// Returns whether the flag is armed.
        /// </summary>
        internal static bool Arm(int completedQuota, bool playTakeover, bool isHost)
        {
            _hasCeremonyOnlyQuota = false;
            _ceremonyOnlyQuota = 0;
            DropAwaiting();
            if (playTakeover)
            {
                _hasArmedQuota = true;
                _armedQuota = completedQuota;
                _armedConfirmed = isHost;
                QuotaTakeoverHandoff.QuotaJustCompleted = true;
                return true;
            }

            _hasArmedQuota = false;
            _armedQuota = 0;
            _armedConfirmed = false;
            QuotaTakeoverHandoff.QuotaJustCompleted = false;
            if (isHost)
            {
                _hasCeremonyOnlyQuota = true;
                _ceremonyOnlyQuota = completedQuota;
            }
            return false;
        }

        /// <summary>
        /// Client: the host's payload decision for <paramref name="quota"/>. A true confirms an
        /// arm still held for that quota; a false clears it. True when it cleared the arm.
        /// </summary>
        internal static bool OnPayloadDecision(int quota, bool takeoverEnabled)
        {
            if (!takeoverEnabled)
                return TryDisarm(quota);
            if (_hasArmedQuota && _armedQuota == quota)
                _armedConfirmed = true;
            return false;
        }

        /// <summary>
        /// Host: the decision the registry just recorded in <paramref name="quota"/>'s payload. A
        /// rollover leg that ran earlier in the same rollover armed from the previous payload, so
        /// its arm becomes the owed ceremony, or its owed ceremony becomes an arm, to match.
        /// True when it moved anything.
        /// </summary>
        internal static bool OnHostDecision(int quota, bool playTakeover)
        {
            if (!playTakeover)
            {
                if (!TryDisarm(quota))
                    return false;
                _hasCeremonyOnlyQuota = true;
                _ceremonyOnlyQuota = quota;
                return true;
            }

            if (!_hasCeremonyOnlyQuota || _ceremonyOnlyQuota != quota)
                return false;
            _hasCeremonyOnlyQuota = false;
            _ceremonyOnlyQuota = 0;
            _hasArmedQuota = true;
            _armedQuota = quota;
            _armedConfirmed = true;
            QuotaTakeoverHandoff.QuotaJustCompleted = true;
            return true;
        }

        /// <summary>
        /// Clears the takeover flag when it is still armed for <paramref name="quota"/>. True when
        /// it was; false (and nothing changes) for any other quota or an unarmed flag.
        /// </summary>
        internal static bool TryDisarm(int quota)
        {
            if (!_hasArmedQuota || _armedQuota != quota || !QuotaTakeoverHandoff.QuotaJustCompleted)
                return false;
            _hasArmedQuota = false;
            _armedQuota = 0;
            _armedConfirmed = false;
            QuotaTakeoverHandoff.QuotaJustCompleted = false;
            return true;
        }

        /// <summary>
        /// At orbit: consumes the takeover flag. <paramref name="quota"/> is the quota it was
        /// armed for, or <paramref name="fallbackQuota"/> when something outside this gate set it.
        /// </summary>
        internal static bool TryTakeArmed(int fallbackQuota, out int quota) =>
            TryTakeArmed(fallbackQuota, out quota, out _);

        /// <summary>
        /// <see cref="TryTakeArmed(int, out int)"/>, also saying whether the arm was confirmed:
        /// the host's own, or (client) the host's true decision received after the arm.
        /// </summary>
        internal static bool TryTakeArmed(int fallbackQuota, out int quota, out bool hostConfirmed)
        {
            quota = _hasArmedQuota ? _armedQuota : fallbackQuota;
            hostConfirmed = _hasArmedQuota && _armedConfirmed;
            _hasArmedQuota = false;
            _armedQuota = 0;
            _armedConfirmed = false;
            if (!QuotaTakeoverHandoff.QuotaJustCompleted)
                return false;
            QuotaTakeoverHandoff.QuotaJustCompleted = false;
            return true;
        }

        /// <summary>Client, at orbit: an unconfirmed takeover for <paramref name="quota"/> waits for the host's decision.</summary>
        internal static void AwaitDecision(int quota, bool skipOrbitDelay)
        {
            _hasAwaitingQuota = true;
            _awaitingQuota = quota;
            _awaitingSkipOrbitDelay = skipOrbitDelay;
        }

        /// <summary>
        /// Client: consumes the orbit wait for <paramref name="quota"/> when the host's decision
        /// for it arrives. False (and nothing changes) when no wait is held for that quota.
        /// </summary>
        internal static bool TryTakeAwaiting(int quota, out bool skipOrbitDelay)
        {
            skipOrbitDelay = _awaitingSkipOrbitDelay;
            if (!_hasAwaitingQuota || _awaitingQuota != quota)
                return false;
            DropAwaiting();
            return true;
        }

        /// <summary>
        /// Client: the host announced <paramref name="quota"/>'s ceremony, so its presentation of
        /// that quota is over. Drops an arm or an orbit wait still held for it; true when it did.
        /// </summary>
        internal static bool OnHostCeremonyAnnounced(int quota)
        {
            bool dropped = TryDisarm(quota);
            if (_hasAwaitingQuota && _awaitingQuota == quota)
            {
                DropAwaiting();
                dropped = true;
            }
            return dropped;
        }

        /// <summary>Forgets the orbit wait (the ship left, or a newer completion superseded it).</summary>
        internal static void DropAwaiting()
        {
            _hasAwaitingQuota = false;
            _awaitingQuota = 0;
            _awaitingSkipOrbitDelay = false;
        }

        /// <summary>
        /// Host, at orbit: the completed quota it owes a ceremony or a takeover for, left in place.
        /// A takeover flag set outside this gate is adopted as the host's own arm for
        /// <paramref name="fallbackQuota"/> (the quota <see cref="TryTakeArmed(int, out int)"/>
        /// would start it for), so the host's decision can still move it. False when nothing is
        /// owed.
        /// </summary>
        internal static bool TryGetHostPending(int fallbackQuota, out int quota)
        {
            if (_hasCeremonyOnlyQuota)
            {
                quota = _ceremonyOnlyQuota;
                return true;
            }
            if (!QuotaTakeoverHandoff.QuotaJustCompleted)
            {
                quota = 0;
                return false;
            }
            if (!_hasArmedQuota)
            {
                _hasArmedQuota = true;
                _armedQuota = fallbackQuota;
                _armedConfirmed = true;
            }
            quota = _armedQuota;
            return true;
        }

        /// <summary>Host, at orbit: consumes the owed ceremony of a skipped takeover.</summary>
        internal static bool TryTakeCeremonyOnly(out int quota)
        {
            quota = _ceremonyOnlyQuota;
            if (!_hasCeremonyOnlyQuota)
                return false;
            _hasCeremonyOnlyQuota = false;
            _ceremonyOnlyQuota = 0;
            return true;
        }

        /// <summary>Host: the quota whose takeover just started, for a stop that never reaches its end.</summary>
        internal static void OnHostTakeoverStarted(int quota)
        {
            _hasHostTakeoverQuota = true;
            _hostTakeoverQuota = quota;
        }

        /// <summary>Host: consumes the running takeover's quota (normal end or forced stop).</summary>
        internal static bool TryTakeHostTakeover(out int quota)
        {
            quota = _hostTakeoverQuota;
            if (!_hasHostTakeoverQuota)
                return false;
            _hasHostTakeoverQuota = false;
            _hostTakeoverQuota = 0;
            return true;
        }

        /// <summary>
        /// Disconnect / save reset / a fired crew (#1741): forgets every quota this gate tracks.
        /// The handoff flag itself is left to its existing owners, exactly as before #1741.
        /// </summary>
        internal static void Reset()
        {
            _hasArmedQuota = false;
            _armedQuota = 0;
            _armedConfirmed = false;
            _hasCeremonyOnlyQuota = false;
            _ceremonyOnlyQuota = 0;
            _hasHostTakeoverQuota = false;
            _hostTakeoverQuota = 0;
            DropAwaiting();
        }
    }
}
