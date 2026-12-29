namespace KhaozEngine.TileWorld;

internal static class TileWaterPublicationOverlap
{
    internal static bool Overlap(TileWaterPublication.Group first, TileWaterPublication.Group second) =>
        ChangesInputsOf(first, second) || ChangesInputsOf(second, first);

    internal static bool ChangesInputsOf(TileWaterPublication.Group changed, TileWaterPublication.Group waiting)
    {
        if (Touches(waiting, changed.Region, changed.Plane)) return true;
        foreach (TileWaterPublication.Member member in changed.Members)
            if (Touches(waiting, member.Key.Region, member.Key.Plane)) return true;
        return false;
    }

    internal static bool Touches(TileWaterPublication.Group group, RegionCoord region, int plane)
    {
        if (group.Region == region && group.Plane == plane) return true;
        foreach (TileWaterPublication.Member member in group.Members)
        {
            if (member.Key.Region == region && member.Key.Plane == plane) return true;
            if (member.Key.Plane != plane) continue;
            foreach (var source in member.Request.Observed)
                if (source.Region == region) return true;
        }
        return false;
    }
}
