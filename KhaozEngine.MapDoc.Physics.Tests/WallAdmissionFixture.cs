using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.MapDoc.Physics;

internal static class WallAdmissionFixture
{
    internal static MapScopedSurfaces Acquire(MapSceneAdmission admission)
    {
        var key = new MapPatchKey("sparse-wall", 0, 0);
        var set = new MapSurfaceSet();
        set.Refs.Add(new(key.SurfaceId, MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, ""));
        var patch = new MapSurfacePatch
        {
            Key = key, Width = 64, Depth = 64,
            Heights = new int[65 * 65],
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto),
                64 * 64).ToArray(),
            Presence = new ulong[64],
        };
        patch.SetPresent(0, 0, true);
        MapLatticeVertex first = new(key.SurfaceId, patch.CornerAddress(0, 0));
        MapLatticeVertex last = new(key.SurfaceId, patch.CornerAddress(1, 0));
        patch.Records.AddRange([
            new MapBoundaryChain("lower", MapChainKind.SurfaceEdge, key, [new(first, null), new(last, null)]),
            new MapBoundaryChain("upper", MapChainKind.Authored, null, [new(first, 100), new(last, 100)]),
            new MapWallStrip("wall", new("lower", key), new("upper", key), MapStripFacing.Front, 1),
            new MapWallStrip("second-wall", new("lower", key), new("upper", key), MapStripFacing.Front, 1),
        ]);
        set.Patches.Add(key, patch);
        var source = MapDocumentSurfaceSource.Capture(new MapDocument { Surfaces = set });
        var scope = new MapSurfaceScope(default, new(-1, -65), new(65, 1), null, null,
            [MapSurfaceRole.SupportFloor], null, new()) { SceneAdmission = admission };
        return MapScopedSurfaces.Acquire(source, scope, []);
    }
}
