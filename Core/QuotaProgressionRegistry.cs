using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
namespace Y4NGZCompany.Core
{
    internal static partial class QuotaProgressionRegistry
    {
        private const string LedgerSaveKey = "Y4NGZCompany.QuotaProgressionLedger.v1";
        private static readonly Dictionary<int, QuotaMilestoneConfig> Milestones = new Dictionary<int, QuotaMilestoneConfig>();
        private static ConfigEntry<bool> _enabled;
        private static ManualLogSource _log;

        private static QuotaTakeoverPayload _currentPayload;
        private static bool _hasCurrentPayload;

        // One SHA-256 for media and audio alike, so a host and a client can never hash
        // the same bytes two different ways.
        private static string ComputeSha256(string path) => TakeoverAudioPolicy.ComputeSha256(path, out _);
    }
}
