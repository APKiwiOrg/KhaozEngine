using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.MapDoc.Support;

/// <summary>Prepares point-independent support facts once per acquisition, so many points share them.</summary>
public static class MapSupportPreparation
{
    public static MapPreparedSupport Prepare(MapScopedSurfaces view) => new(view);

    /// <summary>Prepares support for one foliage chunk scope. Records, footprints and seams are read once here, so the
    /// per-cell selections of a chunk preparation share them and no candidate ever reads them.</summary>
    internal static MapPreparedSupport PrepareFoliage(MapScopedSurfaces view, bool reuseMembership = true, MapPreparedFoliageMembership? store = null)
    {
        var prepared = new MapPreparedSupport(view, reuseMembership, store);
        _ = prepared.Footprints;
        _ = prepared.Seams;
        return prepared;
    }
}
