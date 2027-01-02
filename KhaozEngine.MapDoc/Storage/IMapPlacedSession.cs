using System.Collections.Generic;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>A session whose surfaces can stand somewhere else than on their lattice, so only it knows what a window lies over.</summary>
internal interface IMapPlacedSession
{
    /// <summary>True when the window lies over the patch by the rule of the search, whatever its filters say.</summary>
    bool Meets(MapSurfacePatch patch);
    /// <summary>The records of buildings that lie over a window, also where no floor of theirs does.</summary>
    IReadOnlyList<MapRecordRef> Over(MapExactRect window);
}
