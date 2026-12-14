namespace Y4NGZCompany.ShipSystems.Takeover
{
    /// <summary>Which quota's reward screen this peer last sent and showed.</summary>
    internal sealed class QuotaAnnouncementRecord
    {
        // Host one-shot: the last quota whose unlocks were announced, persisted per save so it
        // survives reloads and mid-save mod updates; LastSentSaveName is the save it was read for.
        internal int LastSentQuota = -1;
        internal string LastSentSaveName;

        // Every peer: the last quota whose reward screen went on screen this session.
        internal int LastShownQuota = -1;

        /// <summary>
        /// No quota of this run has been announced or shown yet: the crew was fired, or this peer
        /// left the lobby. A null <paramref name="saveName"/> leaves the sent quota to be loaded
        /// from the save on its next read.
        /// </summary>
        internal void Reset(string saveName)
        {
            LastSentQuota = -1;
            LastSentSaveName = saveName;
            LastShownQuota = -1;
        }
    }
}
