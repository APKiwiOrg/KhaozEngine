using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>Ground that a window reads and does not draw may save work, never change what is drawn.</summary>
public sealed class NativeMapTerrainNeighbourTests
{
    /// <summary>Four patches around one corner with random paint. Cells of an eighth of a metre are smaller than the soft edge.</summary>
    [Theory]
    [InlineData(1, 1, 1, false)]
    [InlineData(2, 1, 1, false)]
    [InlineData(3, 1, 1, true)]
    [InlineData(4, 8, 1, false)]
    [InlineData(5, 8, 1, true)]
    [InlineData(7, 1, .125f, true)]
    public void PartsOfUndrawnPatches_DrawTheSameGroundAsTheirWholes(int seed, int cellsPerMetre, float scale, bool wide)
    {
        using var fixture = Corner(seed, cellsPerMetre, wide);
        if (scale != 1) fixture.Document.NativeResourceTransforms =
            [new(MapPrefabChildKind.Surface, "ground", new(3, 0, -5, 0, scale), new string('a', 64))];
        foreach (int patches in new[] { 1, 2 })
        {
            float size = scale / cellsPerMetre;
            float west = 57.5f * size, east = (patches == 1 ? 61.5f : 70.5f) * size, south = -61.5f * size, north = -57.5f * size;
            if (scale != 1) { west += 3; east += 3; south -= 5; north -= 5; }
            var scene = Acquire(fixture, west, south, east, north);
            Assert.Equal(4, scene.Surfaces.Patches.Count);
            var parts = Draw(fixture, scene, whole: false);
            var wholes = Draw(fixture, scene, whole: true);
            Assert.Equal(patches, parts.Patches);
            AssertSame(wholes, parts);
            Assert.InRange(parts.PreparedFaces, 1, wholes.PreparedFaces - 1);
        }
    }

    /// <summary>A seam joins the deck to the floor under it, so paint of a floor patch that is not drawn still acts on the deck.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndrawnPatchUnderAJoinedSurface_StillActsOnItsPaint(bool seamInside)
    {
        using var fixture = DeckOverFloor(seamInside);
        MapScopedScene Window() => seamInside ? Acquire(fixture, .5f, -1.75f, 8, -1.25f) : Acquire(fixture, .5f, -.75f, 8, -.25f);
        var scene = Window();
        Assert.False(scene.SurfaceView.Meets(new("floor", 1, 0)));
        var actual = Draw(fixture, scene, whole: false);
        AssertSame(Draw(fixture, scene, whole: true), actual);
        fixture.Document.Surfaces.Patches[new("floor", 1, 0)].Cells.AsSpan().Fill(Bare);
        Refresh(fixture);
        var without = Draw(fixture, Window(), whole: false);
        Assert.NotEqual(Vertices(without, "deck"), Vertices(actual, "deck"));
    }

    /// <summary>The distance to an edge changes in its last bit with the length of that edge, so all ground that shows the paint stays.</summary>
    [Fact]
    public void CellsThatShowASoftPaintOfTheWindow_StayBesideTheRim()
    {
        const int soft = 60 * 64 + 2, under = 60 * 64 + 3, other = 60 * 64 + 4;
        using var fixture = Corner(1, (x, z) => (x, z) switch
        {
            (66, 60) => Soft with { Cut = MapOverlayCut.DiagonalHalf, Topology = MapCellTopology.Auto },
            (67, 60) => Bare with { Underlay = Soft.Overlay },
            _ => x < 64 ? Soft : Bare,
        });
        MapSlotCellMask Kept()
        {
            var scene = Acquire(fixture, 57.5f, -61.5f, 61.5f, -57.5f);
            var held = scene.Surfaces;
            return new MapTerrainNeighbours(scene, held).Cells(held.Patches[new("ground", 1, 0)])!;
        }
        var kept = Kept();
        Assert.True(kept.Contains(soft));
        Assert.True(kept.Contains(under));
        Assert.False(kept.Contains(other));

        var surfaces = fixture.Document.Surfaces;
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = "paint", Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = "ground" });
        var paint = surfaces.Patches[new("ground", 0, 0)].Clone();
        paint.Key = new("paint", 0, 0);
        paint.Records.Clear();
        surfaces.Patches.Add(paint.Key, paint);
        Refresh(fixture);
        Assert.True(Kept().Contains(other));
    }

    /// <summary>The nearest point of the long edge is its far end, and the cell unit has no exact binary value.</summary>
    [Fact]
    public void StraightEdge_KeepsItsLength()
    {
        using var fixture = Empty(new MapLatticeFrame(new(784759, 2452342), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0));
        AddPatch(fixture, 0, 0, 3, 5, (x, z) => z < 2 && x < 1 ? Bare : Soft);
        AddPatch(fixture, -1, 57, 7, 5, (_, z) => z < 2 ? Bare : Soft);
        Refresh(fixture);
        var scene = Acquire(fixture, .5f, -.75f, .75f, -.5f, padding: 2);
        Assert.Equal(2, scene.Surfaces.Patches.Count);
        var actual = Draw(fixture, scene, whole: false);
        Assert.Equal(1, actual.Patches);
        AssertSame(Draw(fixture, scene, whole: true), actual);
    }

    [Fact]
    public void TurnedSurface_KeepsTheLengthOfItsEdges()
    {
        using var fixture = Pair();
        fixture.Document.NativeResourceTransforms = [new(MapPrefabChildKind.Surface, "ground", new(0, 0, 0, Math.Atan2(9, 40), 41.0 / 128), new string('a', 64))];
        var scene = Acquire(fixture, 19.25f, -5.21f, 19.38f, -5.10f, padding: 2);
        Assert.Equal(2, scene.Surfaces.Patches.Count);
        Assert.Equal(1, Draw(fixture, scene, whole: false).Patches);
        AssertSame(Draw(fixture, scene, whole: true), Draw(fixture, scene, whole: false));
    }

    /// <summary>A record brings in the neighbour here, and no drawn object does. The view has read it, the effective context does not hold it.</summary>
    [Fact]
    public void NeighbourThatOnlyARecordBrought_TakesPartInTheSoftEdge()
    {
        using var fixture = Pair();
        var patches = fixture.Document.Surfaces.Patches;
        MapPatchKey left = new("ground", 0, 0), right = new("ground", 1, 0);
        var far = patches[left].Clone();
        far.Key = new("ground", 0, -2);
        patches.Add(far.Key, far);
        patches[right].Records.Add(new MapSpaceDoc("outside", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patches[left].Records.Add(new MapSpaceFootprint("cells", new("outside", right), left, [62],
            new(MapBoundKind.SupportFloor, "ground", null), new(MapBoundKind.OpenTop, null, null)));
        Refresh(fixture);
        var near = Acquire(fixture, 62.25f, .25f, 62.75f, .75f, drawNorth: 130);
        var padded = Acquire(fixture, 62.25f, .25f, 62.75f, .75f, drawNorth: 130, padding: 2);
        Assert.False(near.SurfaceView.EffectiveContext!.Surfaces.Patches.ContainsKey(right));
        Assert.True(near.Surfaces.Patches.ContainsKey(right));
        var drawn = Draw(fixture, near, whole: false);
        AssertSame(Draw(fixture, near, whole: true), drawn);
        AssertSame(Draw(fixture, padded, whole: false), drawn);
    }

    /// <summary>One cell in the corner of a large empty patch. Compiling it needs room for the whole patch, and the drawn patch comes later.</summary>
    [Fact]
    public void AlmostEmptyNeighbour_IsCompiledInItsOldPlace()
    {
        using var fixture = Empty(new MapLatticeFrame(new(1, 8), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0));
        AddPatch(fixture, 0, 0, 64, 64, (_, _) => Bare, (x, z) => (x, z) == (63, 0));
        AddPatch(fixture, 1, 1, 1, 1, (_, _) => Soft);
        Refresh(fixture);
        var scene = Acquire(fixture, 8.18f, -.1f, 8.21f, -.03f, padding: .5);
        Assert.Equal(2, scene.Surfaces.Patches.Count);
        var actual = Draw(fixture, scene, whole: false);
        Assert.Equal(1, actual.Patches);
        AssertSame(Draw(fixture, scene, whole: true), actual);
    }

    /// <summary>The drawn ground has its soft paint from an override alone. A moved override covers parts of faces.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SoftPaintOfAnOverride_ReachesTheNeighbour(bool partial)
    {
        using var fixture = Pair();
        var surfaces = fixture.Document.Surfaces;
        surfaces.Patches[new("ground", 0, 0)].Cells.AsSpan().Fill(Bare);
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = "paint", Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = "ground" });
        AddPatch(fixture, 0, 62, 2, 5, (_, _) => Soft, surface: "paint");
        if (partial) fixture.Document.NativeResourceTransforms = [new(MapPrefabChildKind.Surface, "paint", new(.25, 0, 0, 0, 1), new string('a', 64))];
        Refresh(fixture);
        var scene = Acquire(fixture, 62.25f, -.75f, 62.75f, -.25f, padding: 2);
        Assert.Equal(partial, scene.PaintRegions.Values.Any(p => p.Regions.Count > 0));
        var drawn = Draw(fixture, scene, whole: false);
        Assert.Equal(1, drawn.Patches);
        Assert.Contains(Vertices(drawn, "ground"), c => c.X is > 0 and < 1);
        AssertSame(Draw(fixture, scene, whole: true), drawn);
    }

    /// <summary>The neighbour shows two other soft paints, and its one cell inside the rim is what puts the larger outline first.</summary>
    [Fact]
    public void SoftPaintThatOnlyTheNeighbourShows_GetsNoOutline()
    {
        using var fixture = Empty(new MapLatticeFrame(new(1, 8), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0));
        AddPatch(fixture, 0, 0, 64, 16, (x, z) => (x, z) == (63, 1) || z == 15 && x % 2 == 0 ? Soft with { Underlay = 11, Overlay = 10 } : Soft with { Overlay = 12 },
            (x, z) => (x, z) == (1, 1) || (x, z) == (63, 1) || x is 0 or 63 && z is >= 2 and < 15 || z == 15);
        AddPatch(fixture, 1, 1, 1, 1, (_, _) => Soft);
        Refresh(fixture);
        var scene = Acquire(fixture, 8.18f, -.1f, 8.21f, -.03f, padding: .5);
        Assert.Equal(2, scene.Surfaces.Patches.Count);
        var actual = Draw(fixture, scene, whole: false);
        Assert.Equal(1, actual.Patches);
        AssertSame(Draw(fixture, scene, whole: true), actual);
    }

    /// <summary>Soft paint lies only beside the drawn ground, in its cells or in a region over part of its faces.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawnGroundWithoutSoftPaint_PreparesOnlyWhatItDraws(bool region)
    {
        using var fixture = region ? Pair() : Corner(1, 1, wide: true);
        var surfaces = fixture.Document.Surfaces;
        foreach (var patch in surfaces.Patches.Values) if (region || patch.Key == new MapPatchKey("ground", 0, 0)) patch.Cells.AsSpan().Fill(Bare);
        if (region)
        {
            surfaces.Refs.Add(surfaces.Refs[0] with { Id = "paint", Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = "ground" });
            AddPatch(fixture, 0, 0, 1, 1, (_, _) => Soft, surface: "paint");
            surfaces.Patches[new("paint", 0, 0)].Heights.AsSpan().Clear();
            fixture.Document.NativeResourceTransforms = [new(MapPrefabChildKind.Surface, "paint", new(64.25, 0, -.25, 0, .5f), new string('a', 64))];
        }
        Refresh(fixture);
        var scene = region ? Acquire(fixture, 62.25f, -.75f, 62.75f, -.25f, padding: 2) : Acquire(fixture, 57.5f, -61.5f, 61.5f, -57.5f);
        Assert.Equal(region, scene.PaintRegions.Values.Any(p => p.Regions.Count > 0));
        var drawn = Draw(fixture, scene, whole: false);
        Assert.Equal(1, drawn.Patches);
        AssertSame(Draw(fixture, scene, whole: true), drawn);
        // Each face is counted once as ground and once as mesh.
        Assert.Equal(2L * drawn.Faces.Count, drawn.PreparedFaces);
    }

    static readonly MapSurfaceCell Bare = new(10, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.ForceSwNe);
    static readonly MapSurfaceCell Soft = new(10, 11, MapOverlayCut.Full, 0, MapCellFlags.FeatherOverlay, MapCellTopology.ForceSwNe);

    static NativeSceneFixture Corner(int seed, int cellsPerMetre, bool wide)
    {
        var random = new Random(seed);
        return Corner(cellsPerMetre, (_, _) => wide && random.Next(8) != 0 ? Soft : Cell(random));
    }

    static MapSurfaceCell[] Cells(MapSurfacePatch patch, Func<long, long, MapSurfaceCell> cell) => Enumerable.Range(0, patch.Width * patch.Depth)
        .Select(i => cell(patch.Key.SlotX * 64 + patch.CellMinX + i % patch.Width, patch.Key.SlotZ * 64 + patch.CellMinZ + i / patch.Width)).ToArray();

    static NativeSceneFixture Corner(int cellsPerMetre, Func<long, long, MapSurfaceCell> cell)
    {
        const int size = 7;
        var fixture = Empty(new MapLatticeFrame(new(1, cellsPerMetre), new(1, 100), MapRowDirection.NegativeZ, MapHeightDatum.WorldY0));
        foreach (var (x, z) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
        {
            var patch = new MapSurfacePatch { Key = new("ground", x, z), CellMinX = x == 0 ? 64 - size : 0, CellMinZ = z == 0 ? 64 - size : 0, Width = size, Depth = size };
            patch.Heights = Enumerable.Range(0, (size + 1) * (size + 1)).Select(i =>
                100 + ((x * 64 + patch.CellMinX + i % (size + 1)) * 7 + (z * 64 + patch.CellMinZ + i / (size + 1)) * 13) % 11).ToArray();
            patch.Cells = Cells(patch, cell);
            patch.Presence = [(1UL << (size * size)) - 1];
            Add(fixture, patch);
        }
        Refresh(fixture);
        return fixture;
    }

    static MapSurfaceCell Cell(Random random)
    {
        if (random.Next(3) == 0) return Bare with { Underlay = (ushort)(10 + random.Next(3)) };
        var cut = (MapOverlayCut)random.Next(4);
        return new(random.Next(4) == 0 ? (ushort)12 : (ushort)10, 11, cut, cut == MapOverlayCut.Full ? (byte)0 : (byte)random.Next(4),
            random.Next(5) == 0 ? MapCellFlags.None : MapCellFlags.FeatherOverlay, MapCellTopology.Auto);
    }

    /// <summary>Two patches side by side. Two bare rows, then three soft ones.</summary>
    static NativeSceneFixture Pair()
    {
        var fixture = Empty(MapLatticeFrame.ImportedMetreCentimetre);
        AddPatch(fixture, 0, 62, 2, 5, (_, z) => z < 2 ? Bare : Soft);
        AddPatch(fixture, 1, 0, 3, 5, (_, z) => z < 2 ? Bare : Soft);
        Refresh(fixture);
        return fixture;
    }

    static void AddPatch(NativeSceneFixture fixture, int slot, int first, int width, int depth, Func<int, int, MapSurfaceCell> cell,
        Func<int, int, bool>? present = null, string surface = "ground")
    {
        var patch = new MapSurfacePatch
        {
            Key = new(surface, slot, 0), CellMinX = first, Width = width, Depth = depth,
            Heights = Enumerable.Repeat(125, (width + 1) * (depth + 1)).ToArray(),
            Cells = Enumerable.Range(0, width * depth).Select(i => cell(slot * 64 + first + i % width, i / width)).ToArray(),
            Presence = new ulong[(width * depth + 63) / 64],
        };
        for (int i = 0; i < width * depth; i++) patch.SetPresent(i % width, i / width, present?.Invoke(i % width, i / width) ?? true);
        fixture.Document.Surfaces.Patches.Add(patch.Key, patch);
    }

    /// <summary>The seam lies at the west end of the deck, on the rim of a drawn floor patch. Or it lies at the east end, in the
    /// middle of the bare ground of a floor patch that is not drawn.</summary>
    static NativeSceneFixture DeckOverFloor(bool seamInside)
    {
        var fixture = Empty(MapLatticeFrame.ImportedMetreCentimetre, "deck");
        var surfaces = fixture.Document.Surfaces;
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = "floor", Frame = surfaces.Refs[0].Frame with { CellUnitMetres = new(1, 4) } });
        MapSurfacePatch Patch(string surface, int slot, int firstRow, int width, int depth, Func<int, int, int> height, Func<int, int, MapSurfaceCell> cell) => new()
        {
            Key = new(surface, slot, 0), CellMinZ = firstRow, Width = width, Depth = depth,
            Heights = Enumerable.Range(0, (width + 1) * (depth + 1)).Select(i => height(i % (width + 1), i / (width + 1))).ToArray(),
            Cells = Enumerable.Range(0, width * depth).Select(i => cell(i % width, i / width)).ToArray(),
            Presence = Enumerable.Range(0, (width * depth + 63) / 64).Select(w => (w + 1) * 64 <= width * depth ? ulong.MaxValue : (1UL << (width * depth % 64)) - 1).ToArray(),
        };
        int row = seamInside ? 1 : 0, column = seamInside ? 17 : 0, floorColumn = seamInside ? 68 : 0;
        var deck = Patch("deck", 0, row, 17, 1, (_, _) => 125, (_, _) => Soft);
        var near = Patch("floor", 0, 0, 64, 4, (x, _) => x == 0 && !seamInside ? 125 : 25, (_, _) => Soft);
        var far = seamInside ? Patch("floor", 1, 0, 9, 12, (x, z) => x == 4 && z is >= 4 and <= 8 ? 125 : 25, (x, z) => x is 1 or 2 && z is 5 or 6 ? Soft : Bare)
            : Patch("floor", 1, 0, 4, 4, (_, _) => 25, (x, z) => x is 1 or 2 && z is 1 or 2 ? Soft : Bare);
        deck.EdgeSubdivisions.Add(new(seamInside ? 16 : 0, 0, seamInside ? MapCellEdge.East : MapCellEdge.West, 4));
        foreach (var patch in new[] { deck, near, far }) Add(fixture, patch);
        var floor = seamInside ? far : near;
        var pairs = Enumerable.Range(0, 5).Select(k => (First: new MapLatticeVertex("deck", MapLatticeAddress.Create(4 * column, 4 * row + k, 4)),
            Second: new MapLatticeVertex("floor", MapLatticeAddress.Corner(floorColumn, 4 * row + k)))).ToArray();
        var seam = new MapSurfaceSeam("stairs", new(deck.Key, pairs[0].First, pairs[^1].First), new(floor.Key, pairs[0].Second, pairs[^1].Second), pairs);
        deck.Records.Add(seam);
        Assert.Empty(MapSeamValidator.Validate(seam, MapScopedSurfaces.CompleteView(surfaces)));
        Refresh(fixture);
        return fixture;
    }

    static NativeSceneFixture Empty(MapLatticeFrame frame, string surface = "ground")
    {
        var (closure, _) = NativeRenderAssetFixtures.TexturelessMaterials(3);
        var fixture = NativeSceneFixtures.Create("terrain-feather") with { Assets = closure };
        fixture.Document.NativeAssets = closure.Roots.ToList();
        fixture.Document.Surfaces.Patches.Clear();
        fixture.Document.Surfaces.Refs[0] = fixture.Document.Surfaces.Refs[0] with { Id = surface, Frame = frame };
        return fixture;
    }

    /// <summary>The outdoors over every cell makes a window read the patches beside it.</summary>
    static void Add(NativeSceneFixture fixture, MapSurfacePatch patch)
    {
        var patches = fixture.Document.Surfaces.Patches;
        var space = new MapRecordRef("outside-" + patch.Key.SurfaceId, patches.Keys.FirstOrDefault(k => k.SurfaceId == patch.Key.SurfaceId) is { SurfaceId: not null } first ? first : patch.Key);
        if (space.Anchor == patch.Key) patch.Records.Add(new MapSpaceDoc(space.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint(FormattableString.Invariant($"cells-{patch.Key.SurfaceId}-{patch.Key.SlotX}-{patch.Key.SlotZ}"), space, patch.Key,
            (from z in Enumerable.Range(0, patch.Depth) from x in Enumerable.Range(0, patch.Width) select (patch.CellMinZ + z) * 64 + patch.CellMinX + x).ToArray(),
            new(MapBoundKind.SupportFloor, patch.Key.SurfaceId, null), new(MapBoundKind.OpenTop, null, null)));
        patches.Add(patch.Key, patch);
    }

    static void Refresh(NativeSceneFixture fixture)
    {
        var surfaces = fixture.Document.Surfaces;
        for (int i = 0; i < surfaces.Refs.Count; i++)
            surfaces.Refs[i] = surfaces.Refs[i] with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surfaces.Refs[i], surfaces.Patches.Where(p => p.Key.SurfaceId == surfaces.Refs[i].Id)
                    .Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p.Value))))
            };
    }

    static MapScopedScene Acquire(NativeSceneFixture fixture, float west, float south, float east, float north, float? drawNorth = null, double padding = 0)
    {
        var acquired = NativeSceneFixtures.Open(fixture, false).Acquire(new MapSceneScope(new(WorldFrame.Origin, new(west, south), new(east, north), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(west, -1, south, east, 5, drawNorth ?? north), MapSceneChannels.Terrain, padding));
        Assert.True(acquired.Witness.CompleteForScope, string.Join("\n", acquired.Findings));
        return Assert.IsType<MapScopedScene>(acquired.Scene);
    }

    sealed record Drawn(IReadOnlyList<MapPreparedResource> Resources, IReadOnlyList<MapFaceKey> Faces, long PreparedFaces, long PeakBytes)
    {
        internal int Patches => Faces.Select(f => f.Patch).Distinct().Count();
    }

    static Drawn Draw(NativeSceneFixture fixture, MapScopedScene scene, bool whole)
    {
        using var observed = new MapTerrainFeatherIndex.Work { WholeNeighboursForTests = whole }.ObserveForTests();
        var proofs = MapRenderExtentValidator.Validate(fixture.Assets, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(fixture.Assets, [], ["mat-0", "mat-1", "mat-2"], proofs, new(new())).Input!;
        var admission = new MapSceneAdmission(new());
        using var admitted = admission.Enter();
        using var batch = NativeMapTerrain.Prepare(scene, input, new Dictionary<ushort, string> { [10] = "mat-0", [11] = "mat-1", [12] = "mat-2" });
        var recorder = new MapDrawRecorder();
        batch.Register(new("closure", "source", "scope", "policy", 7), recorder);
        return new(recorder.Snapshot().Resources, batch.CanonicalFaces.Select(f => f.Face.Key).ToArray(), admission.PreparedFaces, admission.PeakBytes);
    }

    /// <summary>A higher peak would refuse a window that an allowance of bytes admits today.</summary>
    static void AssertSame(Drawn expected, Drawn actual)
    {
        Assert.InRange(actual.PeakBytes, 1, expected.PeakBytes);
        Assert.Equal(expected.Faces, actual.Faces);
        Assert.Equal(expected.Resources.Select(r => r.Reference), actual.Resources.Select(r => r.Reference));
        Assert.Equal(expected.Resources.Select(r => r.PayloadDigest), actual.Resources.Select(r => r.PayloadDigest));
        foreach (var (before, after) in expected.Resources.Zip(actual.Resources))
            NativeMapTerrainFeatherIndexTests.AssertMeshBits((MapTerrainResource)before.Payload, (MapTerrainResource)after.Payload);
    }

    static Vector4[] Vertices(Drawn drawn, string owner) => drawn.Resources.Where(r => r.Reference.Key.OwnerId == owner)
        .SelectMany(r => ((MapTerrainResource)r.Payload).BorrowMesh.Vertices).Select(v => v.Color).ToArray();
}
