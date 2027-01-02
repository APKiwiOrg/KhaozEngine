using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The shore as a small part of a wide map.</summary>
internal static class MapScenesLedge
{
    /// <summary>Belongs to a record that no window over the shore needs.</summary>
    internal static MapFoliageMask FarMask { get; } = new("far-mask", new(MapPrefabReferenceScope.World, MapPrefabChildKind.Record, "far-edge"),
        new(MapSupportBindingKind.Surface, "floor", null, null, null, null), MapFoliageClearanceKind.Solid, new(-100, -100, 100, 100));

    internal static MapDocument Extend(MapDocument document)
    {
        document.NativeResourceTransforms = [new(MapPrefabChildKind.Record, FarMask.Owner.Id, new(1280, 0, 0, 0, 1), new string('a', 64))];
        var wide = new MapScenesFarPatch(document);
        wide.Store(FarRecord.ChainOfOtherGround);
        wide.Store(FarRecord.StripOfANearChain);

        // The shore names a space of the pier too, and a window over both has to ask what touches the pier.
        MapSurfacePatch pier = wide.Add("floor", MapSurfaceRole.SupportFloor, 64, 100), mast = wide.Add("mast", MapSurfaceRole.SupportFloor, 1280, 900);
        wide.Near.Records.Add(MapScenesFarPatch.Exterior("inlet") with { Parent = new("harbour", pier.Key) });
        pier.Records.Add(MapScenesFarPatch.Exterior("harbour"));
        mast.Records.AddRange([MapScenesFarPatch.Exterior("moored"), new MapSpaceFootprint("moored-cells", new("moored", mast.Key), pier.Key, [0, 1],
            new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null))]);
        return document;
    }
}
