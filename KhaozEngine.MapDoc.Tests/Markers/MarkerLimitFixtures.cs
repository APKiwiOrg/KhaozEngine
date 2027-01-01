using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Prefabs;

namespace KhaozEngine.Tests.MapDoc.Markers;

/// <summary>Invented marker fixtures sized against query profiles that the tests name. Nothing here reads a committed file.</summary>
internal static partial class MarkerFixtures
{
    /// <summary>Stacked with its top level replaced by one square metre of 1/64 m cells beside the markers and 100 m up, which nine
    /// open exterior spaces cover with one whole-lattice footprint each. Every footprint is anchored on the cave patch, so the
    /// support scope of the disabled marker inspects all 36,864 cells, more than the 32,769 metadata checks that 32 page reads
    /// allow and far fewer than the default allows. The top level makes room, so discovery stays within 32 page reads.
    /// An empty prefab section routes every resolver-2 entry point through effective expansion.</summary>
    internal static MarkerFixture WideBounds()
    {
        MarkerFixture stacked = Stacked();
        MapDocument document = stacked.Document;
        foreach (string level in new[] { "floor-7", "ceiling-7" })
        {
            document.Surfaces.Refs.RemoveAll(s => s.Id == level);
            document.Surfaces.Patches.Remove(new(level, 0, 0));
        }
        var fine = new MapPatchKey("fine-floor", 2, 0);
        document.Surfaces.Refs.Add(MixedResolutionFixtures.Surface(fine.SurfaceId, MapPatchKey.SlotCells, MapSurfaceRole.SupportFloor)
            with
        { SemanticSha256 = new string('0', 64) });
        document.Surfaces.Patches.Add(fine, MixedResolutionFixtures.Patch(fine, MapPatchKey.SlotCells, MapPatchKey.SlotCells, (_, _) => 640_000));
        MapSurfacePatch anchor = document.Surfaces.Patches[new("floor-0", 0, 0)];
        int[] cells = Enumerable.Range(0, MapPatchKey.SlotCells * MapPatchKey.SlotCells).ToArray();
        for (int i = 1; i <= 9; i++)
        {
            anchor.Records.Add(new MapSpaceDoc("wide-" + i, MapSpaceKind.Exterior, null, null, [], [], [], []));
            anchor.Records.Add(new MapSpaceFootprint("wide-" + i + "-cells", new("wide-" + i, anchor.Key), fine, cells,
                new(MapBoundKind.SupportFloor, fine.SurfaceId, null), new(MapBoundKind.OpenTop, null, null)));
        }
        document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 64, MaxZ = 64 };
        document.PlayableBounds = new() { MinX = -64, MinZ = -64, MaxX = 64, MaxZ = 64 };
        document.Prefabs = new(1, 1, [], []);
        return stacked;
    }

    /// <summary>The payload-1 prefab instance over a SupportFloor of 289 one-cell patches, a 17 by 17 grid of 2 m slots
    /// at 1/32 m cells around the origin. One open exterior space covers them with a one-cell footprint anchored on each
    /// patch, so whole-view coverage prepares 289 context patches, over the default 256 MaxContextPatches. No marker or
    /// placement queries support, so resolution itself stays within the default profile.</summary>
    internal static MarkerFixture ContextGrid()
    {
        MarkerFixture fixture = Create("prefab-basic");
        MapDocument document = fixture.Document;
        document.Surfaces.Refs.Add(MixedResolutionFixtures.Surface("grid-floor", 32, MapSurfaceRole.SupportFloor));
        var anchor = new MapPatchKey("grid-floor", -8, -8);
        for (int z = -8; z <= 8; z++)
            for (int x = -8; x <= 8; x++)
            {
                var key = new MapPatchKey("grid-floor", x, z);
                MapSurfacePatch patch = MixedResolutionFixtures.Patch(key, 1, 1, (_, _) => 0);
                if (key == anchor) patch.Records.Add(new MapSpaceDoc("grid", MapSpaceKind.Exterior, null, null, [], [], [], []));
                patch.Records.Add(new MapSpaceFootprint($"grid-{x + 8}-{z + 8}", new("grid", anchor), key, [0],
                    new(MapBoundKind.SupportFloor, "grid-floor", null), new(MapBoundKind.OpenTop, null, null)));
                document.Surfaces.Patches.Add(key, patch);
            }
        PrefabFixtures.SealWorldParent(document);
        return fixture;
    }
}
