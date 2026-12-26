using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_mask_mode;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Fresh worlds for product reads, the managed twins of native/tests/tiles_product_fixture.hpp, and the comparison of every product of two worlds.</summary>
internal static class TileProductFixture
{
    internal static void Fill<T>(this TileLayer<T> layer, T value) where T : unmanaged, IEquatable<T>
    {
        for (int i = 0; i < layer.Length; i++) layer[i] = value;
    }

    /// <summary>Soil on key 9, water on key 4 and a two by one archetype "oak" with a deck behind a null surface slot.</summary>
    internal static TileWorldCatalogs Catalogs()
    {
        var catalogs = TileWorldCatalogs.LoadJson("""
            {"materials":[{"id":9,"name":"soil","color":"#ffffff"},{"id":4,"name":"water","color":"#ffffff"}],
             "archetypes":[{"id":"oak","name":"tree","meshRef":"tree.glb"}]}
            """, "fixture");
        catalogs.Materials[4].Kind = GroundMaterialKind.Water;
        var oak = catalogs.Archetypes["oak"];
        oak.SizeX = 2;
        oak.CollisionKind = TileCollisionKind.Solid;
        oak.WalkSurfaces = [null!, new() { Height = 2f }];
        return catalogs;
    }

    /// <summary>Two planes, residents (2,0), (-1,0) and (0,0) in that order, (0,1) known but unloaded and one clearance rule.</summary>
    internal static TileWorldDocument Complete()
    {
        const int marked = TileRegion.Size + 1;
        var document = new TileWorldDocument { PlaneCount = 2 };
        document.UnloadedRegionHashes.Add(new(0, 1), "AbC");
        document.SetClearance(new("meshes", rules: [new("trees", ["tree"], ["wall"])]));
        foreach (int rx in (int[])[2, -1, 0])
        {
            var region = document.GetOrCreateRegion(new(rx, 0));
            var ground = region.Planes[0];
            (ground.Heights = new(TileRegion.TileCount)).Fill((short)25);
            (ground.Underlay = new(TileRegion.TileCount)).Fill((ushort)9);
            ground.Settings = new(TileRegion.TileCount);
            ground.Heights[marked] = -40;
            ground.Underlay[marked] = 4;
            ground.Settings[marked] = (byte)TileSettings.Blocked;
            region.Objects.Add(new() { Id = 100 + rx, ArchetypeId = "oak", X = region.Coord.OriginX + 3, Z = 4, Rotation = 5 });
        }
        return document;
    }

    /// <summary>The step 7008 shape: one height, one settings byte too many and a present overlay shape with no elements.</summary>
    internal static TileWorldDocument ShortLayers()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.Heights = [1];
        plane.Settings = new(TileRegion.TileCount + 1);
        plane.OverlayShape = [];
        return document;
    }

    /// <summary>The step 7009 shape, a null object and a null marker, over one valid height layer.</summary>
    internal static TileWorldDocument NullSlots()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var region = document.GetOrCreateRegion(default);
        (region.Planes[0].Heights = new(TileRegion.TileCount)).Fill((short)12);
        region.Objects.Add(null!);
        region.Markers.Add(null!);
        return document;
    }

    internal static TileNativeRead Read(TileWorldDocument document, TileWorldCatalogs? catalogs) =>
        TileNativeMirror.Read(document, catalogs, TileReadScope.Full);

    /// <summary>Compares a live managed failure with a native outcome by exception type and parameter name.</summary>
    internal static void AssertSameFailure(Action live, in khaoz_tiles_product_outcome outcome)
    {
        var expected = Record.Exception(live);
        var actual = TileProductOutcome.Read(outcome).ToException();
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal((expected as ArgumentException)?.ParamName, (actual as ArgumentException)?.ParamName);
    }

    /// <summary>Runs one attempt on a borrow, which no lambda can capture, and returns its failure.</summary>
    internal static T Refused<T>(in TileNativeRead read, Action<TileNativeRead> attempt) where T : Exception
    {
        try
        {
            attempt(read);
        }
        catch (T error)
        {
            return error;
        }
        throw new Xunit.Sdk.XunitException($"Expected {typeof(T).Name}.");
    }

    /// <summary>The answers of one product, in the order of the questions.</summary>
    internal sealed record Product(string Name, object[] Rows);

    /// <summary>What every subject is asked: the same regions and planes, and the tile of each object by slot.</summary>
    internal sealed record Questions(RegionCoord[] Regions, TileCoord[][] Objects, int PlaneCount, float TileSize)
    {
        internal static Questions Of(TileWorldDocument document)
        {
            RegionCoord[] regions = [.. document.Regions.Keys, .. document.UnloadedRegionHashes.Keys];
            return new(regions, [.. regions.Select(key => document.GetRegion(key)?.Objects.Select(placed => placed.Coord).ToArray() ?? [])],
                document.PlaneCount, document.TileSize);
        }

        /// <summary>At least one tile of every row and column of a region, and the tile of each of its objects.</summary>
        internal IEnumerable<TileCoord> Tiles(int region, int plane)
        {
            const int stride = 41;
            for (int i = 0; i < TileRegion.TileCount; i += stride)
                yield return new(Regions[region].OriginX + i % TileRegion.Size, Regions[region].OriginZ + i / TileRegion.Size, plane);
            foreach (var tile in Objects[region]) yield return tile with { Plane = plane };
        }
    }

    private sealed class Answers
    {
        private readonly Dictionary<string, List<object>> _rows = [];

        internal Product[] All => [.. _rows.Select(product => new Product(product.Key, [.. product.Value]))];

        /// <summary>Two failures would pass for agreement, so no product may fail here.</summary>
        internal void Add<T>(string product, IEnumerable<T> rows, khaoz_tiles_product_outcome outcome = default) where T : notnull
        {
            Assert.Equal((product, 0), (product, outcome.kind));
            if (!_rows.TryGetValue(product, out var answers)) _rows.Add(product, answers = []);
            answers.AddRange(rows.Cast<object>());
        }
    }

    /// <summary>Compares every native product of two documents with each other and with its own live answer, and leaves both documents as they were.</summary>
    internal static void CompareProducts(TileWorldDocument control, TileWorldDocument subject,
        TileWorldCatalogs controlCatalogs, TileWorldCatalogs subjectCatalogs)
    {
        var asked = Questions.Of(control);
        RegionState[] controlState = RegionState.Of(control), subjectState = RegionState.Of(subject);

        // The control has to stay without a mirror, so another document publishes its regions.
        var published = new TileWorldDocument { TileSize = control.TileSize, PlaneCount = control.PlaneCount, PlaneHeight = control.PlaneHeight };
        foreach (var region in control.Regions.Values) published.AttachRegion(region);
        foreach (var (key, hash) in control.UnloadedRegionHashes) published.UnloadedRegionHashes.Add(key, hash);
        published.SetClearance(control.Clearance);
        using var mirror = published.StartNativeMirror();

        AssertSame(Answer(published, control, controlCatalogs), Answer(subject, subject, subjectCatalogs));
        Assert.Null(control.TileTracking);
        RegionState.AssertKept(controlState, control);
        RegionState.AssertKept(subjectState, subject);

        Product[] Answer(TileWorldDocument document, TileWorldDocument live, TileWorldCatalogs catalogs)
        {
            var map = TileCollisionBaker.Bake(live, catalogs);
            using var mapMirror = map.StartNativeMirror();
            using var flags = TileMapMirror.Read(map);
            using var read = Read(document, catalogs);
            return Products(read, flags, asked, catalogs, live, map);
        }
    }

    internal static void AssertSame(Product[] expected, Product[] actual)
    {
        Assert.Equal(expected.Select(product => product.Name), actual.Select(product => product.Name));
        foreach (var (wanted, given) in expected.Zip(actual))
        {
            int same = wanted.Rows.Zip(given.Rows).TakeWhile(pair => pair.First.Equals(pair.Second)).Count();
            Assert.Equal((wanted.Name, wanted.Rows.Length, same, wanted.Rows.ElementAtOrDefault(same)),
                (given.Name, given.Rows.Length, same, given.Rows.ElementAtOrDefault(same)));
        }
    }

    /// <summary>Every product of one borrowed world and one borrowed flag map, compared with the live answers unless there is no document.</summary>
    internal static Product[] Products(in TileNativeRead read, in TileMapRead flags, Questions asked, TileWorldCatalogs catalogs,
        TileWorldDocument? live = null, TileCollisionMap? map = null)
    {
        var answers = new Answers();
        for (int region = 0; region < asked.Regions.Length; region++)
        {
            for (int plane = 0; plane < asked.PlaneCount; plane++)
            {
                AddLayers(answers, read, asked.Regions[region], plane, catalogs, live);
                foreach (var tile in asked.Tiles(region, plane))
                {
                    AddPoint(answers, read, tile, asked.TileSize, catalogs, live);
                    AddMoves(answers, flags, tile, map);
                }
            }
            AddObjects(answers, read, asked.Regions[region], asked.Objects[region].Length, catalogs, live);
            AddCollision(answers, read, flags, asked.Regions[region].Rect, catalogs, live, map);
        }

        using var baked = new TileBakeParityTests.Baked(TileBakeParityTests.Bake(read, out var outcome));
        var full = baked.Copy();
        if (live is not null) TileBakeParityTests.AssertLive(TileCollisionBaker.Bake(live, catalogs), full);
        answers.Add("bake", TileBakeParityTests.Rows(full), outcome);

        var stored = TileMapParityTests.Capture(flags.Copy());
        if (map is not null) TileMapParityTests.AssertRows(TileMapParityTests.Capture(map), stored);
        answers.Add("flag map", TileBakeParityTests.Rows(new(stored, [])));

        var found = TileClearanceRuleRows.Exposed(TileClearanceAdapter.Check(read, Meshes(catalogs)));
        if (live is not null) Assert.Equal(TileClearanceRuleRows.Exposed(TileWorldClearance.Check(live, catalogs, Meshes(catalogs))), found);
        answers.Add("clearance", found);
        return answers.All;
    }

    /// <summary>A slab with a dot inside it, so that two pieces on one tile overlap by half a metre.</summary>
    internal static ClearanceRulesOracle.Source Mesh(string reference) => new(reference, ClearanceRulesOracle.Loaded,
        [new(-1f, 2f, -1f), new(1f, 2f, -1f), new(-1f, 2f, 1f), new(1f, 2f, 1f), default, new(0f, 0.5f, 0f)], [0, 1, 2, 1, 3, 2, 5, 5, 5]);

    private static TileClearanceRuleRows.Meshes Meshes(TileWorldCatalogs catalogs) =>
        new([.. catalogs.Archetypes.Values.Select(archetype => archetype.MeshRef).Distinct().Select(Mesh)]);

    private static void AddLayers(Answers answers, in TileNativeRead read, RegionCoord region, int plane, TileWorldCatalogs catalogs,
        TileWorldDocument? live)
    {
        var mesh = TileMeshParityTests.Build(read, live, region, plane, out var outcome);
        answers.Add("ground mesh", TileMeshParityTests.MeshRows(mesh), outcome);
        var water = TileWaterParityTests.Collect(read, live, catalogs, region, plane, out outcome);
        answers.Add("water", TileWaterParityTests.Rows(water), outcome);
        answers.Add("water mask", TileWaterMaskParityTests.Rows(TileWaterMaskParityTests.Compare(Covered(), KHAOZ_TILES_MASK_COMPONENTS)));
        var walk = TileWalkRowsParityTests.Walk(read, live, catalogs, region, plane, out outcome);
        answers.Add("walk rows", walk.SelectMany(TileWalkRowsParityTests.Fields), outcome);
        var boxes = TileBoxParityTests.Placed(read, live, catalogs, region, plane, out outcome);
        answers.Add("placed boxes", boxes.SelectMany(box => TileBoxParityTests.Fields(box, attached: true)), outcome);
        foreach (var box in boxes)
            answers.Add("single boxes", TileBoxParityTests.Fields(TileBoxParityTests.Place(read, live, catalogs,
                TileBoxParityTests.Attached(region, box.object_slot, box.box_slot), out outcome), attached: true), outcome);
        var rect = region.Rect;
        answers.Add("lowest corner",
            [TileLowestParityTests.Lowest(read, live, new(plane, rect.X, rect.X + rect.Width, rect.Z, rect.Z + rect.Height))]);

        bool[,] Covered()
        {
            var mask = new bool[TileRegion.Size, TileRegion.Size];
            foreach (var part in water.Rectangles)
                for (int cell = 0; cell < part.Width * part.Height; cell++)
                    mask[part.X - region.OriginX + cell % part.Width, part.Z - region.OriginZ + cell / part.Width] = true;
            return mask;
        }
    }

    private static void AddPoint(Answers answers, in TileNativeRead read, TileCoord tile, float tileSize, TileWorldCatalogs catalogs,
        TileWorldDocument? live)
    {
        float x = (tile.X + 0.3f) * tileSize, z = -(tile.Z + 0.6f) * tileSize;
        TileDrawnParityTests.Point point = new(x, z, tile.Plane);
        TileGroundRayParityTests.Ray ray = new(new(x, 12f, z), new(0.02f, -1f, 0.01f), Plane: tile.Plane);
        khaoz_tiles_product_outcome outcome;
        foreach (bool strict in (bool[])[false, true])
            answers.Add("corners", TileLatticeParityTests.CornerRows(
                TileLatticeParityTests.Compare(read, live, strict, tile, out outcome), strict), outcome);
        answers.Add("bilinear height", TileDrawnParityTests.HeightRows(
            TileLatticeParityTests.Compare(read, live, x, z, tile.Plane, out outcome)), outcome);
        answers.Add("cells", [TileCellsParityTests.Drawable(read, live, new(tile), out outcome)], outcome);
        var cell = TileCellsParityTests.Cell(read, live, new(tile), out var triangles, out outcome);
        answers.Add("cells", TileCellsParityTests.CellRows(cell, triangles), outcome);
        answers.Add("lattice positions", TileCellsParityTests.Bits(
            TileCellsParityTests.Position(read, live, new(tile, Point: (byte)TileLatticePoint.Ne), out outcome)), outcome);
        answers.Add("drawn height", TileDrawnParityTests.HeightRows(TileDrawnParityTests.Sample(read, live, point, out outcome)), outcome);
        answers.Add("ground ray", TileGroundRayParityTests.HitRows(TileGroundRayParityTests.Cast(read, live, ray, out outcome)), outcome);
        answers.Add("water tiles", [TileWaterParityTests.IsWater(read, live, catalogs, tile, out outcome)], outcome);
        answers.Add("walk height", TileDrawnParityTests.HeightRows(
            TileWalkParityTests.Sample(read, live, catalogs, point, out outcome)), outcome);
        answers.Add("walk ray", TileGroundRayParityTests.HitRows(
            TileWalkParityTests.Cast(read, live, catalogs, ray, out outcome)), outcome);
    }

    private static void AddMoves(Answers answers, in TileMapRead flags, TileCoord tile, TileCollisionMap? map)
    {
        foreach (var direction in (TileDirection?[])[null, TileDirection.E, TileDirection.NW])
        {
            bool allowed = direction is { } step ? flags.CanStep(tile, step, 1) : flags.CanStand(tile, 1);
            if (map is not null) Assert.Equal(new TileMovementParityTests.Query(tile, direction, 1).Live(map), allowed);
            answers.Add("movement", [allowed]);
        }
    }

    private static void AddObjects(Answers answers, in TileNativeRead read, RegionCoord region, int slots, TileWorldCatalogs catalogs,
        TileWorldDocument? live)
    {
        if (slots == 0) return;
        khaoz_tiles_product_outcome outcome;
        for (uint slot = 0; slot < slots; slot++)
        {
            var asked = TilePlacementParityTests.Attached(region, slot, new(region.OriginX, region.OriginZ, 0));
            answers.Add("placements", TilePlacementParityTests.Fields(
                TilePlacementParityTests.Place(read, live, catalogs, asked, out outcome), attached: true), outcome);
        }
        var (boxes, decks) = TilePhysicsRowsParityTests.Project(read, live, catalogs, region, thickness: 0.25f, out outcome);
        answers.Add("physics rows", boxes.Concat(decks).SelectMany(TilePhysicsRowsParityTests.Fields), outcome);
    }

    /// <summary>One rebake of a whole region, and one walk from its first corner to two goals.</summary>
    private static void AddCollision(Answers answers, in TileNativeRead read, in TileMapRead flags, TileRect region, TileWorldCatalogs catalogs,
        TileWorldDocument? live, TileCollisionMap? map)
    {
        using var rebaked = new TileBakeParityTests.Baked(TileBakeParityTests.Rebake(read, flags, region, 0, out var outcome));
        var copy = rebaked.Copy();
        if (live is not null) TileRebakeParityTests.AssertLive(map!, copy, region, 0, live, catalogs);
        answers.Add("rebake", TileBakeParityTests.Rows(copy), outcome);

        TileCoord start = new(region.X + 1, region.Z + 1, 0);
        var walk = new TilePathRows.Query(Ordered: true, start, Plane: 0, BodySize: 1, Radius: 16,
            [start with { X = start.X + 11, Z = start.Z + 8 }, start with { X = start.X + 2, Z = start.Z + 12 }]);
        var path = TilePathBridgeTests.Native(flags, walk, scratch: null, out int goal);
        if (map is not null) TilePathBridgeTests.AssertSame(walk.Live(map, new(), out int winner), winner, path, goal);
        answers.Add("path", (object[])[path.Reached, path.End, goal, .. path.Tiles]);
    }

    /// <summary>What a comparison has to leave alone in one region.</summary>
    private sealed record RegionState(TileRegion Region, bool Dirty, object?[] Parts, byte[] Body)
    {
        internal static RegionState[] Of(TileWorldDocument document) => [.. document.Regions.Values.Select(region => new RegionState(region, region.Dirty,
        [
            .. region.Planes.SelectMany(plane => (object?[])
                [plane.Heights, plane.Underlay, plane.Overlay, plane.OverlayShape, plane.OverlayRotation, plane.Settings]),
            .. region.Objects, .. region.Objects.Select(placed => placed.Tags), .. region.Markers,
        ], TileFormatCorpus.Body(region)))];

        /// <summary>The body shows a changed value or order, and the parts show an array or a list that was replaced.</summary>
        internal static void AssertKept(RegionState[] before, TileWorldDocument document)
        {
            var after = Of(document);
            Assert.Equal(before.Select(region => region.Region), after.Select(region => region.Region));
            foreach (var (old, now) in before.Zip(after))
            {
                Assert.Equal((old.Region.Coord, old.Dirty, old.Parts.Length), (now.Region.Coord, now.Dirty, now.Parts.Length));
                Assert.All(old.Parts.Zip(now.Parts), part => Assert.Same(part.First, part.Second));
                Assert.Equal(old.Body, now.Body);
            }
        }
    }
}
