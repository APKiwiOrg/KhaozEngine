using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

public static partial class TileWorldFile
{
    private static void SaveMarkedRegions(TileWorldDocument doc, TileSaveLock lease, bool force, TileSaveFault fault,
        TileSavedContent? authored)
    {
        List<TileRegion>? changed = null;
        if (!force && authored is not null)
            foreach (var region in doc.LoadedRegions)
                if (!region.Dirty && !authored.RegionMatches(region)) (changed ??= []).Add(region);

        if (changed is not null)
            foreach (var region in changed) region.Dirty = true;
        try { SaveLocked(doc, lease, force, fault); }
        catch
        {
            if (changed is not null)
                foreach (var region in changed) region.Dirty = false;
            throw;
        }
    }
}
