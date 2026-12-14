using System;

namespace Y4NGZCompany.Core
{
    public readonly struct QuotaTokenGrantRequest
    {
        public readonly int CompletedQuota;
        public readonly int TokensPerPlayer;
        public readonly string ActionId;

        /// <summary>
        /// True when this request re-delivers a milestone that already landed in the host ledger,
        /// for example after a late joiner connects. Providers must treat replays as idempotent.
        /// Additive since token-grant protocol v1; older providers simply ignore the field.
        /// </summary>
        public readonly bool IsReplay;

        public QuotaTokenGrantRequest(int completedQuota, int tokensPerPlayer, string actionId)
            : this(completedQuota, tokensPerPlayer, actionId, false)
        {
        }

        public QuotaTokenGrantRequest(int completedQuota, int tokensPerPlayer, string actionId, bool isReplay)
        {
            CompletedQuota = completedQuota;
            TokensPerPlayer = tokensPerPlayer;
            ActionId = actionId ?? string.Empty;
            IsReplay = isReplay;
        }
    }

    public static class QuotaProgressionApi
    {
        /// <summary>
        /// Version of the token-grant contract: the shape of <see cref="QuotaTokenGrantRequest"/> and
        /// the handler registration surface. Providers read this reflectively and refuse to register on
        /// mismatch. A provider that cannot find this constant is talking to a pre-handshake build and
        /// must treat it as version 1. Bump only on a breaking change (removed/renamed/retyped field).
        /// </summary>
        public const int TokenGrantProtocolVersion = 1;

        private static Func<QuotaTokenGrantRequest, bool> _tokenGrantHandler;

        public static void RegisterTokenGrantHandler(Func<QuotaTokenGrantRequest, bool> handler) => _tokenGrantHandler = handler;
        public static void UnregisterTokenGrantHandler(Func<QuotaTokenGrantRequest, bool> handler)
        {
            if (_tokenGrantHandler == handler) _tokenGrantHandler = null;
        }

        internal static bool TryGrantTokens(QuotaTokenGrantRequest request) => _tokenGrantHandler != null && _tokenGrantHandler(request);
        public static bool IsTokenGrantCapabilityAvailable => _tokenGrantHandler != null;
    }
}
