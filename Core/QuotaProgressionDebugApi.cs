namespace Y4NGZCompany.Core
{
    public enum ForcedQuotaCompletionResult
    {
        StartedImmediately,
        QueuedUntilOrbit,
        HostOnly,
        InvalidQuota,
        NotInRound,
        Busy,
        Unavailable
    }

    /// <summary>
    /// Optional debug integration surface. Callers should resolve this type by
    /// reflection so diagnostics remains usable without Y4NGZCompany installed.
    /// </summary>
    public static class QuotaProgressionDebugApi
    {
        /// <summary>
        /// #1741 (F6): the short player-readable reason of the last <see cref="ForceCompletedQuota(int)"/>
        /// or <see cref="ForceCompletedQuota(int, out string)"/> call, so a caller that resolved
        /// only the one-argument overload can still explain an <c>Unavailable</c>. Empty before
        /// the first call.
        /// </summary>
        public static string LastResultReason { get; private set; } = string.Empty;

        public static ForcedQuotaCompletionResult ForceCompletedQuota(int completedQuota) =>
            ForceCompletedQuota(completedQuota, out _);

        /// <summary>
        /// #1741 (F6): as <see cref="ForceCompletedQuota(int)"/>, with a short player-readable
        /// <paramref name="reason"/> for every result (why it was refused, or what started).
        /// </summary>
        public static ForcedQuotaCompletionResult ForceCompletedQuota(int completedQuota, out string reason)
        {
            ForcedQuotaCompletionResult result;
            try
            {
                result = Y4NGZCompany.ShipSystems.Takeover.QuotaTakeoverDebugController
                    .ForceCompletedQuota(completedQuota, out reason);
            }
            catch (System.Exception ex)
            {
                // This file ships with Monitor Takeover, so it logs on Monitor Takeover's channel.
                Y4NGZCore.Diagnostics.ModuleLog.Takeover.LogWarning(
                    // #782: the whole exception, not its message. A bare "Object reference not set"
                    // once cost a full diagnosis pass to locate; the stack names the site.
                    $"QuotaProgressionDebugApi.ForceCompletedQuota failed: {ex}");
                result = ForcedQuotaCompletionResult.Unavailable;
                reason = "Forcing the quota failed: " + ex.Message;
            }
            reason = reason ?? string.Empty;
            LastResultReason = reason;
            return result;
        }
    }
}
