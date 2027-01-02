using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantCellDecisionTraceTests
{
    private static readonly MapLatticeFrame Frame =
        new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
    private static readonly MapPatchKey FloorKey = new("floor", 0, 0);
    private static readonly MapRecordRef Outside = new("outside", FloorKey);
    private static readonly MapRecordRef Room = new("room", FloorKey);
    private static readonly string[] ProofScenes =
    [
        "constant", "touching-room", "touching-ring", "window-edge", "second-footprint", "other-floor",
        "reference-height", "search-band", "near-zero", "fallback", "space-without-footprint",
        "opening", "portal", "link", "seam", "indoor-span", "half-metre", "other-unit", "other-rows", "posed",
        "unavailable", "constant-space", "acquired-edge", "unprepared-other-floor", "minimum-coordinate", "other-lattice", "other-lattice-clear", "posed-room-clear",
    ];

    [Fact]
    public void UnitCellProofMatchesNativeAcrossEveryExclusion()
    {
        var rows = new List<string> { "scene\tcheck" };
        foreach (string scene in ProofScenes)
            rows.Add(FormattableString.Invariant($"{scene}\t{Proof(scene)}"));
        MapPlantGroundTraceTests.Fixture("plant-cell-traps.tsv", rows);
    }

    [Fact]
    public void DirectedSamplesMatchExactSelectionAcrossCellEdges()
    {
        var rows = new List<string> { "scene\tfirst\tsecond\thits" };
        foreach (string scene in new[] { "constant", "constant-space", "search-band", "window-edge", "near-zero", "other-floor" })
        {
            var (view, layer) = Make(scene);
            var support = MapFoliageSupport.Prepare(view, new Dictionary<string, MapPaintRegionSet>(), view.Surfaces,
                layer, new(0, 0), new());
            Assert.Equal(MapFoliageStatus.Complete, support.Status);
            (float X, float Z) start = scene switch
            {
                "search-band" => (5.125f, 5.75f),
                "window-edge" => (8f, 5.25f),
                "near-zero" => (0.25f, 5.25f),
                _ => (5.25f, 5.625f),
            };
            (float X, float Z) end = scene switch
            {
                "search-band" => (5.75f, 5.75f),
                "window-edge" => (8f, 5.75f),
                "near-zero" => (MathF.ScaleB(1f, -61), 5.25f),
                _ => (5.75f, 5.625f),
            };
            var work = new MapFoliageEvaluationWork();
            using var observe = work.ObserveForTests();
            var first = MapPlantGroundTraceTests.Sample(support, start.X, start.Z);
            var second = MapPlantGroundTraceTests.Sample(support, end.X, end.Z);
            using var exact = new MapFoliageEvaluationWork { EveryCellForTests = true }.ObserveForTests();
            Assert.Equal(Bits(first), Bits(MapPlantGroundTraceTests.Sample(support, start.X, start.Z)));
            Assert.Equal(Bits(second), Bits(MapPlantGroundTraceTests.Sample(support, end.X, end.Z)));
            rows.Add(FormattableString.Invariant($"{scene}\t{(int)first.Status}\t{(int)second.Status}\t{work.CellHits}"));
        }
        MapPlantGroundTraceTests.Fixture("plant-cell-points.tsv", rows);
        AcquiredEdge();

        static string Bits(MapFoliageSurfacePoint point)
        {
            var words = new MapGroundWords();
            MapPlantGroundTraceTests.Write(words, point);
            return words.Digest();
        }
    }

    private static void AcquiredEdge()
    {
        var (view, layer) = Make("acquired-edge");
        var floor = view.Surfaces.Single(s => s.Id == FloorKey.SurfaceId);
        var builder = new MapFoliageSupportBuilder(view, new Dictionary<string, MapPaintRegionSet>(), view.Surfaces,
            layer, new(0, 0), new(), null);
        MapExactXz min = new(new(4, 1), new(4, 1)), max = new(new(8, 1), new(8, 1));
        var grid = builder.GridForTests(floor, min, max);
        var candidates = MapFoliageCandidateSupport.Create(view, MapSupportPreparation.Prepare(view), [grid],
            layer.Support, min, max, int.MaxValue, out _, reuseCells: true);
        var work = new MapFoliageEvaluationWork();
        using var monitor = work.ObserveForTests();
        Assert.Equal(MapFoliageStatus.Complete, At(MathF.BitDecrement(5.5f)));
        Assert.Equal(MapFoliageStatus.Complete, At(5.5f));
        Assert.Equal(MapFoliageStatus.Unavailable, At(MathF.BitIncrement(5.5f)));
        Assert.Equal(0, work.CellHits);

        MapFoliageStatus At(float x) => candidates.Occupied(new(MapExactValue.FromSingle(x), new(21, 4)), 1f).Status;
    }

    private static (MapScopedSurfaces View, MapFoliageLayer Layer) Make(string scene)
    {
        var set = new MapSurfaceSet();
        var floor = Patch(FloorKey, scene);
        var gridFrame = scene switch
        {
            "half-metre" => Frame with { CellUnitMetres = new(1, 2) },
            "fallback" => MapLatticeFrame.ImportedMetreCentimetre,
            _ => Frame,
        };
        var floorRef = new MapSurfaceRef(FloorKey.SurfaceId, gridFrame, MapSurfaceRole.SupportFloor,
            scene == "fallback" ? MapPresencePolicy.LegacyTileWorld : MapPresencePolicy.Native, null, null, "");
        set.Refs.Add(floorRef);
        set.Patches.Add(floor.Key, floor);
        if (scene is "other-floor" or "other-unit" or "other-rows" or "unavailable" or "unprepared-other-floor" or "other-lattice" or "other-lattice-clear")
        {
            var other = new MapPatchKey("other", 0, 0);
            var frame = scene == "other-unit" ? Frame with { CellUnitMetres = new(2, 1) }
                : scene == "other-rows" ? Frame with { RowDirection = MapRowDirection.NegativeZ }
                : Frame;
            set.Refs.Add(new(other.SurfaceId, frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            set.Patches.Add(other, Patch(other, "constant"));
        }
        if (scene == "indoor-span")
            set.Refs.Add(new("ceiling", Frame, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null,
                new("inside", Room, 1, 2, []), ""));
        AddRecords(floor, scene);

        var transforms = new Dictionary<string, MapEffectiveTransform>();
        if (scene == "posed") transforms.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, FloorKey.SurfaceId), new(0, 0, 0, 0, 1));
        if (scene is "other-lattice" or "other-lattice-clear")
            transforms.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "other"),
                new(scene == "other-lattice" ? -.5 : 20, 0, .625, .125, 1));
        if (scene == "posed-room-clear")
            transforms.Add(MapEffectiveContext.Key(MapPrefabChildKind.Record, "prism"), new(1, 0, 0, 0, 1));
        var view = transforms.Count == 0 ? MapScopedSurfaces.CompleteView(set)
            : MapScopedSurfaces.CompleteEffective(new(set, transforms, new string('0', 64)));
        if (scene == "near-zero")
            view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Present),
                view.Scope with { LocalMin = new(-1, -1) }, []);
        if (scene == "unavailable")
            view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Missing, surface: "other"), view.Scope, []);
        if (scene == "acquired-edge")
            view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Present),
                view.Scope with { LocalMax = new(5.5f, 16f) }, []);
        var binding = Binding(scene);
        var density = Enumerable.Repeat((byte)255, MapFoliageChunk.ByteLength).ToArray();
        var layer = new MapFoliageLayer(1, "plants", binding, scene == "near-zero" ? 0f : 4f, 4f, 0.125f, 32, 32,
            MapRowDirection.PositiveZ, 1, 0.5f, 1f, 1f, 0f, [new("tuft", 1f)], [],
            [new(1, "ground", MapFoliageMaterialKind.Ordinary)], new("legacy-tile", 1, 0f), false, false,
            0f, 0f, [], [], [], [], [new(new(0, 0), density)]);
        return (view, layer);
    }

    private static int Proof(string scene)
    {
        if (scene == "minimum-coordinate")
        {
            MapExactValue left = new(long.MinValue, 1), right = new(long.MinValue + 1, 1), low = new(1, 1), high = new(2, 1);
            MapExactPoint a = new(left, low, low), b = new(right, high, low),
                c = new(left, low, high), d = new(right, high, high);
            MapExactRect area = new(left, low, right, high);
            try
            {
                return (int)(MapFoliageCellGeometry.TryHeightRange(
                    [new(default, new(a, b, d)), new(default, new(a, d, c))], area, 100, out _, out _)
                    ? MapFoliageCellCheck.Constant : MapFoliageCellCheck.Faces);
            }
            catch (OverflowException) { return (int)MapFoliageCellCheck.Faces; }
        }
        var (view, layer) = Make(scene);
        var floorRef = view.Surfaces.Single(s => s.Id == FloorKey.SurfaceId);
        var builder = new MapFoliageSupportBuilder(view, new Dictionary<string, MapPaintRegionSet>(), view.Surfaces,
            layer, new(0, 0), new(), null);
        MapExactXz min = new(new(0, 1), new(0, 1)), max = new(new(15, 1), new(15, 1));
        MapExactXz gridMin = new(new(scene == "near-zero" ? 0 : 3, 1), new(scene == "fallback" ? -10 : 3, 1));
        var grid = builder.GridForTests(floorRef, gridMin, new(new(10, 1), new(scene == "fallback" ? -3 : 10, 1)));
        int x = scene == "near-zero" ? 0 : 5;
        const int z = 5;
        int slot = z * 64 + x;
        var keys = view.Witness.Present.Select(row => row.Key)
            .Where(key => scene != "unprepared-other-floor" || key == FloorKey);
        var context = MapBoundFaceContext.Prepare(view, keys.Select(p => new MapCellDemand(p, slot)),
            int.MaxValue, int.MaxValue, null, out _);
        Assert.NotNull(context);
        var support = MapSupportPreparation.PrepareFoliage(view, reuseMembership: false);
        var window = new MapExactRect(scene == "window-edge" ? new(11, 2) : min.X, min.Z, max.X, max.Z);
        var proof = MapFoliageCellProof.Create(support, context, grid, layer.Support, window);
        if (proof is null) return -1;
        try { return (int)proof.Check(x, z, grid.Cells[(x, z)]); }
        catch (MapBoundContextException) { return (int)MapFoliageCellCheck.Faces; }
    }

    private static MapSupportBinding Binding(string scene) => scene switch
    {
        "reference-height" => new(MapSupportBindingKind.Space, null, Outside.Id, 1.5f, 2f, 2f),
        "search-band" => new(MapSupportBindingKind.Space, null, Outside.Id, 0.75f, 0f, 0.5f),
        "seam" or "space-without-footprint" or "constant-space" => new(MapSupportBindingKind.Space, null, Outside.Id, 0f, 1f, 2f),
        _ => new(MapSupportBindingKind.Surface, FloorKey.SurfaceId, null, null, null, null),
    };

    private static MapSurfacePatch Patch(MapPatchKey key, string scene)
    {
        const int side = 16;
        var heights = new int[(side + 1) * (side + 1)];
        for (int z = 0; z <= side; z++)
            for (int x = 0; x <= side; x++)
                heights[z * (side + 1) + x] = scene switch
                {
                    "near-zero" => 100 + x,
                    "reference-height" or "search-band" => x <= 5 ? 100 : 200,
                    _ => 100,
                };
        var cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, MapCellTopology.Auto), side * side).ToArray();
        if (scene == "fallback") cells[5 * side + 5] = cells[5 * side + 5] with { Flags = MapCellFlags.NoDraw };
        return new()
        {
            Key = key, CellMinX = 0, CellMinZ = 0, Width = side, Depth = side,
            Heights = heights, Cells = cells, Presence = Enumerable.Repeat(ulong.MaxValue, side * side / 64).ToArray(),
        };
    }

    private static void AddRecords(MapSurfacePatch patch, string scene)
    {
        const int slot = 5 * 64 + 5;
        patch.Records.Add(new MapSpaceDoc(Outside.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        if (scene == "constant-space")
            patch.Records.Add(new MapSpaceDoc("aardvark", MapSpaceKind.Exterior, null, null, [], [], [], []));
        if (scene is "reference-height" or "search-band" or "second-footprint" or "constant-space")
        {
            var footprint = new MapSpaceFootprint("a", Outside, FloorKey, [slot],
                new(MapBoundKind.SupportFloor, FloorKey.SurfaceId, null), new(MapBoundKind.OpenTop, null, null));
            patch.Records.Add(footprint);
            if (scene == "second-footprint") patch.Records.Add(footprint with { Id = "b" });
        }
        if (scene is "touching-room" or "touching-ring" or "indoor-span" or "posed-room-clear")
        {
            patch.Records.Add(new MapSpaceDoc(Room.Id, scene == "indoor-span" ? MapSpaceKind.Cave : MapSpaceKind.Room, Outside, null, [], [], [], []));
            if (scene is "touching-room" or "posed-room-clear")
                patch.Records.Add(new MapPrismDomain("prism", 1, Room, Outside, "instance", "storey", new(Frame, [new(6, 5, 7, 6)], []), 0f, 2f));
            if (scene == "touching-ring")
                patch.Records.Add(new MapPrismDomain("prism", 1, Room, Outside, "instance", "storey", new(Frame, [],
                    [new([MapLatticeAddress.Corner(6, 5), MapLatticeAddress.Corner(7, 5), MapLatticeAddress.Corner(7, 6),
                          MapLatticeAddress.Corner(6, 6)])]), 0f, 2f));
        }
        MapLatticeVertex Corner(int x) => new(FloorKey.SurfaceId, MapLatticeAddress.Corner(x, 7));
        var edge = new MapSurfaceEdgeRef(FloorKey, Corner(7), Corner(8));
        switch (scene)
        {
            case "opening":
                patch.Records.Add(new MapHorizontalOpening("opening", FloorKey, [7 * 64 + 7]));
                break;
            case "portal":
                patch.Records.Add(new MapBoundaryChain("band", MapChainKind.SurfaceEdge, FloorKey,
                    [new(Corner(7), null), new(Corner(8), null)]));
                patch.Records.Add(new MapCavePortal("portal", Outside, Room, [Corner(7), Corner(8)], new("band", FloorKey), null));
                break;
            case "link":
                patch.Records.Add(new MapVerticalLink("link", Outside, Room, [], [], []));
                break;
            case "seam":
                patch.Records.Add(new MapSurfaceSeam("seam", edge, edge, []));
                break;
        }
    }
}
