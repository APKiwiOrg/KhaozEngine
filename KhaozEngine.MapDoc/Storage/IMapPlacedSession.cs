using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>A session whose surfaces can stand somewhere else than on their lattice, so only it knows what a window lies over.</summary>
internal interface IMapPlacedSession
{
    /// <summary>True when the window lies over the patch by the rule of the search, whatever its filters say.</summary>
    bool Meets(MapSurfacePatch patch);
}
