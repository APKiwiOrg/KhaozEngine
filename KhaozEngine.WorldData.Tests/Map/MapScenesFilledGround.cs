using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The yard on ground with a patch in every square of 64 metres, seven by six of them. With two floors the second one lies along the eastern edge of each square.</summary>
internal static class MapScenesFilledGround
{
    const int Square = MapPatchKey.SlotCells, Edge = 4;

    internal static (MapDocument Document, MapAssetClosure Assets) Build(bool twoFloors)
    {
        var (document, assets, _) = MapScenesBuilder.Build("yard");
        document.Bounds = new() { MinX = -3 * Square, MinZ = -4 * Square, MaxX = 4 * Square, MaxZ = 2 * Square };
        MapSurfaceSet set = document.Surfaces;
        MapSurfacePatch first = set.Patches.Values.Single(p => p.Key.SurfaceId == "exterior");
        int outdoors = set.Refs.FindIndex(s => s.Id == "exterior");
        MapSurfaceRef ground = set.Refs[outdoors] = set.Refs[outdoors] with { Frame = set.Refs[outdoors].Frame with { CellUnitMetres = new(1, 1) } };
        if (twoFloors) set.Refs.Add(ground with { Id = "field" });
        set.Patches.Remove(first.Key);
        foreach (int z in Enumerable.Range(-2, 6))
            foreach (int x in Enumerable.Range(-3, 7))
            {
                Add("exterior", x, z, 0, twoFloors ? Square - Edge : Square);
                if (twoFloors) Add("field", x, z, Square - Edge, Edge);
            }
        set.Patches[first.Key].Records.Insert(0, first.Records.Single(r => r is MapSpaceDoc));
        MapScenesBuilder.Seal(document);
        return (document, assets);

        void Add(string floor, int x, int z, int start, int width)
        {
            var key = new MapPatchKey(floor, x, z);
            MapSurfacePatch patch = MixedResolutionFixtures.Patch(key, width, Square, (_, _) => 0);
            patch.CellMinX = start;
            patch.Records.Add(new MapSpaceFootprint($"{floor}-domain/{x}/{z}", new("exterior", first.Key), key,
                [.. from row in Enumerable.Range(0, Square) from column in Enumerable.Range(start, width) select row * Square + column],
                new(MapBoundKind.SupportFloor, floor, null), new(MapBoundKind.OpenTop, null, null)));
            set.Patches.Add(key, patch);
        }
    }

    /// <summary>Windows of every kind: small and large ones, on the corner of four squares and within one, over the yard and over bare ground.</summary>
    internal static IEnumerable<(string Name, MapSceneScope Window)> Windows()
    {
        foreach (bool bare in new[] { false, true })
        {
            string place = bare ? "bare ground: " : "the yard: ";
            float x = bare ? 2 * Square : 0, z = bare ? -2 * Square : 0, corner = bare ? z : -Square;
            yield return (place + "10 m in the middle of a square", At(x + 20, z - 40, 10, 10));
            yield return (place + "10 m on the corner of four squares", At(x - 5, corner - 5, 10, 10));
            yield return (place + "one square", At(x, z - Square, Square, Square));
            yield return (place + "64 m on the corner of four squares", At(x - 32, corner - 32, Square, Square));
        }
        yield return ("4 by 3 squares", At(-2 * Square, -3 * Square, 4 * Square, 3 * Square));
        yield return ("4 by 3 squares, moved by half a square", At(-96, -160, 4 * Square, 3 * Square));

        static MapSceneScope At(float x, float z, float width, float depth) => MapScenesWindow.Create(x, z, x + width - Inset, z + depth - Inset);
    }
    const float Inset = 1f / 4096;
}
