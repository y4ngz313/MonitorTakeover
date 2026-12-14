using System;

namespace Y4NGZCore.Modules.Quota
{
    /// <summary>
    /// The quota-rollover handoff: a rollover is detected in one place and the orbit takeover is
    /// owed somewhere else, later, on the same peer. Plain BCL, so the off-engine harnesses link
    /// this file.
    ///
    /// <para><b>Per-peer, not networked.</b> The state is local to whichever peer's rollover hook
    /// ran. On the host that is the <c>QuotaRolloverFinalized</c> subscriber; on every peer
    /// including the host's loopback it is the <c>SyncNewProfitQuotaClientRpc</c> path, which is
    /// the <b>only</b> thing that arms the flag on a non-host client. Nothing here broadcasts,
    /// and nothing here should start to without also solving the ordering against
    /// <c>AllPlayersHaveRevivedClientRpc</c> that the RPC path gets from reliable-RPC FIFO.</para>
    /// </summary>
    public static class QuotaTakeoverHandoff
    {
        /// <summary>
        /// A quota was fulfilled and the regular Y4NGZ orbit takeover is owed. Set by the
        /// rollover hook, consumed at <c>SetShipReadyToLand</c>.
        /// </summary>
        public static bool QuotaJustCompleted
        {
            get => _quotaJustCompleted;
            set => Assign(ref _quotaJustCompleted, value);
        }

        /// <summary>True when the takeover is owed. The "is anything owed?" question.</summary>
        public static bool AnyPending => _quotaJustCompleted;

        /// <summary>
        /// Raised on every transition of <see cref="QuotaJustCompleted"/>, after the write. Lets a
        /// consumer react to the handoff without polling and without naming the takeover.
        /// </summary>
        public static event Action Changed;

        private static bool _quotaJustCompleted;

        /// <summary>Clears the owed takeover; raises <see cref="Changed"/> only when it was set.</summary>
        public static void ClearAll() => QuotaJustCompleted = false;

        private static void Assign(ref bool field, bool value)
        {
            if (field == value)
                return;

            field = value;
            Raise();
        }

        private static void Raise()
        {
            Action handler = Changed;
            if (handler == null)
                return;

            try
            {
                handler();
            }
            catch (Exception ex)
            {
                // The write has landed; a throwing subscriber must not unwind into the rollover
                // hook that made it.
                ModuleDiagnostics.WarnOnce(
                    "quota.handoff.changed",
                    $"[QuotaRollover] Takeover handoff subscriber failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>Test hook: clear the state and every subscriber.</summary>
        public static void ResetForTests()
        {
            _quotaJustCompleted = false;
            Changed = null;
        }
    }
}
