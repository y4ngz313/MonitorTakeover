using System;
using System.Collections.Generic;

namespace Y4NGZCompany.Bootstrap
{
    /// <summary>
    /// How the takeover recognises its own asset bundle among bundles another loader already
    /// mounted. Engine-free, so tests/TakeoverSoundtrackRegression runs it headless.
    /// </summary>
    internal static class TakeoverBundleProbe
    {
        /// <summary>
        /// True when one of <paramref name="assetNames"/> has <paramref name="probe"/> as its file
        /// name without extension, ignoring case. Bundles list their assets by container path
        /// (<c>assets/modassets/monitortakeover/y4ngz_monitor_takeover.mp4</c>), so only the last
        /// path segment is compared, and the whole stem must match, never a part of it.
        /// </summary>
        internal static bool HasAsset(IReadOnlyList<string> assetNames, string probe)
        {
            if (assetNames == null || string.IsNullOrEmpty(probe)) return false;

            for (int i = 0; i < assetNames.Count; i++)
            {
                string name = assetNames[i];
                if (name == null) continue;

                int start = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1;
                int end = name.LastIndexOf('.');
                if (end < start) end = name.Length;

                if (end - start == probe.Length
                    && string.Compare(name, start, probe, 0, probe.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return true;
            }
            return false;
        }
    }
}
