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
    /// <summary>Four patches around one corner with random paint. Cells of an eighth of a metre are smaller than the soft edge,
    /// which only wide areas of one paint can show.</summary>
    [Theory]
    [InlineData(1, 1, 1, false)]
    [InlineData(2, 1, 1, false)]
    [InlineData(3, 1, 1, true)]
    [InlineData(4, 8, 1, false)]
    [InlineData(5, 8, 1, true)]
    [InlineData(6, 1, .125f, true)]
    public void RimsOfUndrawnPatches_DrawTheSameGroundAsTheirWholes(int seed, int cellsPerMetre, float scale, bool wide)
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
            var rims = Draw(fixture, scene, whole: false);
            var wholes = Draw(fixture, scene, whole: true);
            Assert.Equal(patches, rims.Patches);
            AssertSame(wholes, rims);
            Assert.InRange(rims.PreparedFaces, 1, wholes.PreparedFaces - 1);
        }
    }

    /// <summary>A seam joins the deck to the floor under it, so paint of a floor patch that is not drawn still acts on the deck.</summary>
    [Fact]
    public void UndrawnPatchUnderAJoinedSurface_StillActsOnItsPaint()
    {
        using var fixture = DeckOverFloor();
        var scene = Acquire(fixture, .5f, -.75f, 8, -.25f);
        Assert.False(scene.SurfaceView.Meets(new("floor", 1, 0)));
        var actual = Draw(fixture, scene, whole: false);
        AssertSame(Draw(fixture, scene, whole: true), actual);
        fixture.Document.Surfaces.Patches[new("floor", 1, 0)].Cells.AsSpan().Fill(Bare);
        Refresh(fixture);
        var without = Draw(fixture, Acquire(fixture, .5f, -.75f, 8, -.25f), whole: false);
        Assert.NotEqual(Vertices(without, "deck"), Vertices(actual, "deck"));
    }

    /// <summary>A slanted edge that is cut short changes the last bit of a distance to it, so the cells that can hold one stay.</summary>
    [Fact]
    public void CellsWithSlantedPaint_StayBesideTheRim()
    {
        const int cut = 60 * 64 + 3;
        using var fixture = Corner(1, (x, z) => (x, z) == (67, 60) ? Soft with { Cut = MapOverlayCut.DiagonalHalf, Topology = MapCellTopology.Auto } : Soft);
        MapSlotCellMask Kept()
        {
            var scene = Acquire(fixture, 57.5f, -61.5f, 61.5f, -57.5f);
            var held = scene.Surfaces;
            return new MapTerrainNeighbours(scene.SurfaceView, held).Cells(held.Refs.Single(s => s.Id == "ground"), held.Patches[new("ground", 1, 0)]);
        }
        var kept = Kept();
        Assert.True(kept.Contains(cut));
        Assert.False(kept.Contains(cut + 1));

        var surfaces = fixture.Document.Surfaces;
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = "paint", Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = "ground" });
        var paint = surfaces.Patches[new("ground", 0, 0)].Clone();
        paint.Key = new("paint", 0, 0);
        paint.Records.Clear();
        surfaces.Patches.Add(paint.Key, paint);
        Refresh(fixture);
        Assert.True(Kept().Contains(cut + 1));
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

    [Fact]
    public void GroundWithoutASoftEdge_PreparesOnlyWhatItDraws()
    {
        using var fixture = Corner(1, 1, wide: true);
        foreach (var patch in fixture.Document.Surfaces.Patches.Values) patch.Cells.AsSpan().Fill(Bare);
        Refresh(fixture);
        var scene = Acquire(fixture, 57.5f, -61.5f, 61.5f, -57.5f);
        Assert.Equal(4, scene.Surfaces.Patches.Count);
        var drawn = Draw(fixture, scene, whole: false);
        Assert.Equal(1, drawn.Patches);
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
        foreach (var (slot, first, width) in new[] { (0, 62, 2), (1, 0, 3) })
            fixture.Document.Surfaces.Patches.Add(new("ground", slot, 0), new()
            {
                Key = new("ground", slot, 0), CellMinX = first, Width = width, Depth = 5,
                Heights = Enumerable.Repeat(125, (width + 1) * 6).ToArray(),
                Cells = Enumerable.Range(0, width * 5).Select(i => i / width < 2 ? Bare : Soft).ToArray(),
                Presence = [(1UL << (width * 5)) - 1],
            });
        Refresh(fixture);
        return fixture;
    }

    static NativeSceneFixture DeckOverFloor()
    {
        var fixture = Empty(MapLatticeFrame.ImportedMetreCentimetre, "deck");
        var surfaces = fixture.Document.Surfaces;
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = "floor", Frame = surfaces.Refs[0].Frame with { CellUnitMetres = new(1, 4) } });
        MapSurfacePatch Patch(string surface, int slot, int width, int depth, Func<int, int> height) => new()
        {
            Key = new(surface, slot, 0), Width = width, Depth = depth,
            Heights = Enumerable.Range(0, (width + 1) * (depth + 1)).Select(i => height(i % (width + 1))).ToArray(),
            Cells = Enumerable.Repeat(Soft, width * depth).ToArray(),
            Presence = Enumerable.Range(0, (width * depth + 63) / 64).Select(w => (w + 1) * 64 <= width * depth ? ulong.MaxValue : (1UL << (width * depth % 64)) - 1).ToArray(),
        };
        var deck = Patch("deck", 0, 17, 1, _ => 125);
        var near = Patch("floor", 0, 64, 4, x => x == 0 ? 125 : 25);
        var far = Patch("floor", 1, 4, 4, _ => 25);
        far.Cells.AsSpan().Fill(Bare);
        foreach (int cell in new[] { 5, 6, 9, 10 }) far.Cells[cell] = Soft;
        deck.EdgeSubdivisions.Add(new(0, 0, MapCellEdge.West, 4));
        foreach (var patch in new[] { deck, near, far }) Add(fixture, patch);
        var pairs = Enumerable.Range(0, 5).Select(k => (First: new MapLatticeVertex("deck", k == 2 ? MapLatticeAddress.Create(0, 1, 2) : k % 4 == 0 ? MapLatticeAddress.Corner(0, k / 4) : MapLatticeAddress.Create(0, k, 4)),
            Second: new MapLatticeVertex("floor", MapLatticeAddress.Corner(0, k)))).ToArray();
        var seam = new MapSurfaceSeam("stairs", new(deck.Key, pairs[0].First, pairs[^1].First), new(near.Key, pairs[0].Second, pairs[^1].Second), pairs);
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

    sealed record Drawn(IReadOnlyList<MapPreparedResource> Resources, IReadOnlyList<MapFaceKey> Faces, long PreparedFaces)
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
        return new(recorder.Snapshot().Resources, batch.CanonicalFaces.Select(f => f.Face.Key).ToArray(), admission.PreparedFaces);
    }

    static void AssertSame(Drawn expected, Drawn actual)
    {
        Assert.Equal(expected.Faces, actual.Faces);
        Assert.Equal(expected.Resources.Select(r => r.Reference), actual.Resources.Select(r => r.Reference));
        foreach (var (before, after) in expected.Resources.Zip(actual.Resources))
            NativeMapTerrainFeatherIndexTests.AssertMeshBits((MapTerrainResource)before.Payload, (MapTerrainResource)after.Payload);
    }

    static Vector4[] Vertices(Drawn drawn, string owner) => drawn.Resources.Where(r => r.Reference.Key.OwnerId == owner)
        .SelectMany(r => ((MapTerrainResource)r.Payload).BorrowMesh.Vertices).Select(v => v.Color).ToArray();
}
