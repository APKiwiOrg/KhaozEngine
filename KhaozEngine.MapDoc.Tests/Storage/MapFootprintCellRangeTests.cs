using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

/// <summary>Both acquisitions visit only the footprint cells near the request and answer as the walk over every cell.</summary>
public sealed class MapFootprintCellRangeTests
{
    // A storage slot of the bound floor "low" is one metre wide, so each key read names the metre cell that asked for it.
    static readonly MapRational Fine = new(1, MapPatchKey.SlotCells), Third = new(1, 3), Huge = new(int.MaxValue, 1);
    static readonly int[] Whole = Enumerable.Range(0, MapPatchKey.SlotCells * MapPatchKey.SlotCells).ToArray();
    static readonly MapPatchKey Anchor = new("top", 0, 0);

    /// <summary>The keys the effective and the plain acquisition read for their bounds, in order, and the cells each visits.</summary>
    sealed record Case(MapSurfaceScope Scope, string Effective, string? Plain, long Visits, params MapSpaceFootprint[] Footprints)
    {
        internal MapRowDirection Rows { get; init; }
        internal MapEffectiveTransform? Pose { get; init; }
    }

    static readonly Dictionary<string, Case> Cases = new(StringComparer.Ordinal)
    {
        // The cell reaches past the request on every side.
        ["inside-a-cell"] = new(Window(2.25f, 3.25f, 2.75f, 3.75f), "2,3", "2,3", 1, Cells("a", Anchor)),
        ["cell-lines"] = new(Window(2, 3, 3, 4), "1,2 2,2 3,2 1,3 2,3 3,3 1,4 2,4 3,4", "2,3", 9, Cells("a", Anchor)),
        ["corner"] = new(Window(2, 3, 2, 3), "1,2 2,2 1,3 2,3", "", 4, Cells("a", Anchor)),
        ["zero-width"] = new(Window(2.5f, 3.25f, 2.5f, 3.75f), "2,3", "2,3", 1, Cells("a", Anchor)),
        ["zero-width-on-a-line"] = new(Window(2, 3.25f, 2, 3.75f), "1,3 2,3", "", 2, Cells("a", Anchor)),
        ["slot-line"] = new(Window(64, 0.25f, 64.5f, 0.75f), "63,0 64,0", "64,0", 2, Cells("a", Anchor), Cells("b", Slot(1, 0))),
        // The plain acquisition reads in the order of the footprint ids.
        ["around-the-origin"] = new(Window(-0.5f, -0.5f, 0.5f, 0.5f), "-1,-1 0,-1 -1,0 0,0", "0,0 -1,0 0,-1 -1,-1", 4,
            Cells("a", Anchor), Cells("b", Slot(-1, 0)), Cells("c", Slot(0, -1)), Cells("d", Slot(-1, -1))),
        ["negative-slot-corner"] = new(Window(-64, -64, -63.5f, -63.5f), "-64,-64", "-64,-64", 1, Cells("a", Slot(-1, -1))),
        ["negative-rows"] = new(Window(2, -4, 3, -3), "1,-5 2,-5 3,-5 1,-4 2,-4 3,-4 1,-3 2,-3 3,-3", "2,-4", 9, Cells("a", Anchor))
        { Rows = MapRowDirection.NegativeZ },
        ["negative-rows-around-zero"] = new(Window(0.25f, -0.5f, 0.75f, 0.5f), "0,-1 0,0", "0,-1 0,0", 2,
            Cells("a", Anchor), Cells("b", Slot(0, -1))) { Rows = MapRowDirection.NegativeZ },
        ["scattered"] = new(Window(0.5f, 0.5f, 2.5f, 1.5f), "0,0 1,1", "0,0 1,1", 2, Cells("a", Anchor, 0, 65, 130, 4095)),
        ["over-each-other"] = new(Window(2, 2.375f, 2.5f, 2.5f), "high/1,2 high/2,2 1,2 2,2", "2,2 high/2,2", 5,
            Cells("a", Anchor), Cells("b", new("thirds", 0, 0)) with { Lower = Floor("high") }),
        ["moved"] = new(Window(10.25f, 3.25f, 10.75f, 3.75f), "10,3", null, Whole.Length, Cells("a", Anchor))
        { Pose = new(8, 0, 0, 0, 1) },
        ["turned"] = new(Window(3.25f, -2.75f, 3.75f, -2.25f), "3,-3", null, Whole.Length, Cells("a", Anchor))
        { Pose = new(0, 0, 0, Math.PI / 2, 1) },
    };

    public static TheoryData<string> Names => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void Near_cells_read_what_the_whole_walk_reads(string name)
    {
        Case row = Cases[name];
        foreach (bool effective in row.Plain is null ? new[] { true } : new[] { true, false })
        {
            Outcome near = Run(row, effective, new()), whole = Run(row, effective, new() { EveryFootprintCellForTests = true });
            Assert.Equal(effective ? row.Effective : row.Plain, near.Reads);
            Assert.Equal((MapAcquireStatus.Complete, row.Visits), (near.Status, near.Work.FootprintCellVisits));
            Same(whole, near);
            Assert.Equal(row.Footprints.Sum(f => (long)f.SlotCells.Count), whole.Work.FootprintCellVisits);
        }
    }

    [Theory]
    [InlineData(true, "1,2 2,2 3,2 1,3 2,3 3,3 1,4 2,4 3,4")]
    [InlineData(false, "2,3")]
    public void Far_footprints_cost_no_visit(bool effective, string reads)
    {
        MapSpaceFootprint near = Cells("a", Anchor);
        MapSpaceFootprint[] far = Enumerable.Range(1, 40).Select(i => Cells("far-" + i, Slot(i, i % 3))).ToArray();
        Outcome alone = Run(new(Window(2, 3, 3, 4), "", "", 0, near), effective, new());
        Outcome crowded = Run(new(Window(2, 3, 3, 4), "", "", 0, [near, .. far]), effective, new());
        Assert.Equal((9L, 9L), (alone.Work.FootprintCellVisits, crowded.Work.FootprintCellVisits));
        Assert.Equal((reads, reads), (alone.Reads, crowded.Reads));
    }

    [Fact]
    public void Metadata_allowance_is_charged_for_visited_cells_only()
    {
        // No page read allows one metadata check.
        MapSpaceFootprint[] map = [Cells("a", Anchor), Cells("far", Slot(9, 9))];
        var limits = new MapQueryLimits(MaxPageReads: 0);
        Assert.Equal(MapAcquireStatus.Complete, Run(new(Window(2.25f, 3.25f, 2.75f, 3.75f, limits), "", "", 0, map), true, new()).Status);
        Outcome refused = Run(new(Window(2, 3.25f, 2.75f, 3.75f, limits), "", "", 0, map), true, new());
        Assert.Equal((MapAcquireStatus.CapacityExceeded, new MapSceneCapacity("MaxPageMetadataChecks", 2, 1)), (refused.Status, refused.Capacity));
    }

    /// <summary>A tower of moved floors, each with a room that needs the floor above it, so each floor takes a round of its own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_room_and_each_moved_floor_is_asked_once_in_all_rounds(bool effective)
    {
        const int storeys = 50;
        MapPatchKey[] floors = [.. Enumerable.Range(0, storeys + 1).Select(n => new MapPatchKey($"storey-{n}", 0, 0))];
        MapDocument doc = AcquisitionBoundFixtures.Document();
        foreach (MapPatchKey floor in floors)
        {
            AcquisitionBoundFixtures.Surface(doc, floor.SurfaceId, MapSurfaceRole.SupportFloor);
            AcquisitionBoundFixtures.Add(doc, AcquisitionBoundFixtures.Patch(floor, 300, minX: 20, minZ: 20));
        }
        for (int n = 0; n < storeys; n++)
            AcquisitionBoundFixtures.Room(doc.Surfaces.Patches[floors[n]], $"room-{n}", $"cells-{n}", 20 * MapPatchKey.SlotCells + 20, floors[n + 1].SurfaceId, floors[n + 1].SurfaceId);
        var probe = new R2AcquisitionProbeSource(doc, [floors[0]]);
        var context = new MapEffectiveContext(AcquisitionConformanceFixtures.Context(probe).Surfaces, floors.ToDictionary(
            floor => MapEffectiveContext.Key(MapPrefabChildKind.Surface, floor.SurfaceId), _ => new MapEffectiveTransform(0, 0, 0, 0, 1)), probe.RootSha256);
        var work = new MapAcquisitionWork();
        // One page read allows 1,025 checks. All rooms and floors of each round together would take more.
        MapSurfaceScope window = Window(20.25f, 20.25f, 20.75f, 20.75f, new(MaxPageReads: 1));
        MapScopedAcquisition.Result result = effective ? MapEffectiveAcquisition.Run(probe, window, work, context) : MapScopedAcquisition.Run(probe, window, work);
        Assert.Equal((MapAcquireStatus.Complete, null, (long)storeys), (result.Status, result.Detail, work.FootprintCellVisits));
        Assert.Equal(floors[1..], probe.Session.ExplicitReads);
    }

    [Fact]
    public void Fewer_checks_reveal_the_refusal_of_a_larger_allowance()
    {
        MapSpaceFootprint[] map = [Cells("a", Anchor), Cells("far", new("huge", 67108864, 0), 2)];
        var limited = new MapQueryLimits(MaxPageReads: 1);
        var limitedRow = new Case(Window(2.25f, 3.25f, 2.75f, 3.75f, limited), "", "", 0, map);
        Outcome fullWalk = Run(limitedRow, true, new() { EveryFootprintCellForTests = true });
        Assert.Equal((MapAcquireStatus.CapacityExceeded, new MapSceneCapacity("MaxPageMetadataChecks", 1026, 1025)),
            (fullWalk.Status, fullWalk.Capacity));
        Outcome nearLimited = Run(limitedRow, true, new());
        Assert.Equal(MapAcquireStatus.NotRepresentable, nearLimited.Status);

        var defaultRow = limitedRow with { Scope = Window(2.25f, 3.25f, 2.75f, 3.75f) };
        Outcome nearDefault = Run(defaultRow, true, new());
        Outcome fullDefault = Run(defaultRow, true, new() { EveryFootprintCellForTests = true });
        Assert.Equal(MapAcquireStatus.NotRepresentable, fullDefault.Status);
        Assert.Equal((fullDefault.Status, fullDefault.Detail, fullDefault.Capacity),
            (nearDefault.Status, nearDefault.Detail, nearDefault.Capacity));
    }

    [Fact]
    public void Footprint_outside_the_window_is_not_enumerated()
    {
        MapLatticeFrame frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        MapExactRect window = new(new(2, 1), new(3, 1), new(3, 1), new(4, 1));
        MapSpaceFootprint outside = Cells("outside", Slot(9, 9)) with { SlotCells = new ThrowingCellList() };
        MapSpaceFootprint touching = Cells("touching", Anchor) with { SlotCells = new ThrowingCellList() };

        Assert.Empty(MapFootprintCellRange.Near(frame, outside, window, null));
        Assert.Throws<InvalidOperationException>(() => MapFootprintCellRange.Near(frame, touching, window, null));
    }

    sealed class ThrowingCellList : IReadOnlyList<int>
    {
        public int Count => throw new InvalidOperationException();
        public int this[int index] => throw new InvalidOperationException();
        public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void First_refused_bound_keeps_its_numbers(bool effective)
    {
        var row = new Case(Window(2.25f, 3.25f, 5.75f, 3.75f, new(MaxCandidatePatches: 3)), "", "", 0, Cells("a", Anchor), Cells("far", Slot(9, 9)));
        Outcome near = Run(row, effective, new());
        Assert.Equal((MapAcquireStatus.CapacityExceeded, new MapSceneCapacity("MaxCandidatePatches", 4, 3)), (near.Status, near.Capacity));
        Same(Run(row, effective, new() { EveryFootprintCellForTests = true }), near);
    }

    // The last corner that fits is index 2^32 + 2, so the slot at 2^26 holds two columns that fit and 62 that do not.
    [Theory]
    [InlineData(true, 67108864, 1, true)]
    [InlineData(false, 67108864, 1, true)]
    [InlineData(true, 67108864, 2, false)]
    [InlineData(false, 67108864, 2, false)]
    [InlineData(true, -67108865, 0, false)]
    [InlineData(false, -67108865, 0, false)]
    public void Far_footprint_past_exact_values_still_refuses(bool effective, long slot, int lastCell, bool fits)
    {
        foreach (MapPatchKey lattice in new[] { new MapPatchKey("huge", slot, 0), new("huge", 0, slot) })
        {
            int[] cells = lattice.SlotX == 0 ? [lastCell * MapPatchKey.SlotCells] : [lastCell];
            var row = new Case(Window(2.25f, 3.25f, 2.75f, 3.75f), "", "", 0, Cells("a", Anchor), Cells("far", lattice, cells));
            Outcome near = Run(row, effective, new());
            Assert.Equal(fits ? MapAcquireStatus.Complete : MapAcquireStatus.NotRepresentable, near.Status);
            Same(Run(row, effective, new() { EveryFootprintCellForTests = true }), near);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Far_footprint_past_the_lattice_index_still_refuses(bool effective)
    {
        var row = new Case(Window(2.25f, 3.25f, 2.75f, 3.75f), "", "", 0, Cells("a", Anchor), Cells("far", Slot(long.MaxValue / 64 + 1, 0)));
        (Type? Thrown, MapAcquireStatus? Status) near = Refusal(new());
        Assert.NotEqual((null, MapAcquireStatus.Complete), near);
        Assert.Equal(Refusal(new() { EveryFootprintCellForTests = true }), near);

        (Type?, MapAcquireStatus?) Refusal(MapAcquisitionWork work)
        {
            try { return (null, Run(row, effective, work).Status); }
            catch (OverflowException error) { return (error.GetType(), null); }
        }
    }

    [Fact]
    public void Far_footprint_without_its_effective_surface_still_refuses()
    {
        R2AcquisitionProbeSource probe = Probe(new(Window(2.25f, 3.25f, 2.75f, 3.75f), "", "", 0, Cells("a", Anchor), Cells("far", new("huge", 9, 9))));
        MapSurfaceSet surfaces = AcquisitionConformanceFixtures.Context(probe).Surfaces;
        surfaces.Refs.RemoveAll(s => s.Id == "huge");
        var context = new MapEffectiveContext(surfaces, new Dictionary<string, MapEffectiveTransform>(), probe.RootSha256);
        var error = Assert.Throws<MapDocumentException>(() => MapEffectiveAcquisition.Run(probe, Window(2.25f, 3.25f, 2.75f, 3.75f), null, context));
        Assert.Equal((MapDocumentRefusal.ReferenceMissing, "huge"), (error.Reason, error.SurfaceId));
    }

    // The range relies on this: no cell outside its slot reaches the walk.
    [Theory]
    [InlineData(true, -1)]
    [InlineData(true, 4096)]
    [InlineData(false, -1)]
    [InlineData(false, 4096)]
    public void Cell_outside_its_slot_is_refused_when_its_patch_is_acquired(bool effective, int cell)
    {
        var row = new Case(Window(2.25f, 3.25f, 2.75f, 3.75f), "", "", 0, Cells("a", Anchor));
        R2AcquisitionProbeSource probe = Probe(row);
        MapSurfacePatch patch = probe.Reads[Anchor].Patch!;
        patch.Records[^1] = Cells("a", Slot(9, 9), cell);
        var error = Assert.Throws<MapDocumentException>(() => AcquisitionConformanceFixtures.Run(probe, effective, row.Scope));
        Assert.Equal((MapDocumentRefusal.ValueOutsideRange, "slotCells", (long?)cell), (error.Reason, error.FieldPath, error.ActualInteger));
    }

    sealed record Outcome(MapAcquireStatus Status, string? Detail, MapSceneCapacity? Capacity, string Reads, MapAcquisitionWork Work);

    static void Same(Outcome whole, Outcome near)
    {
        Assert.Equal((whole.Status, whole.Detail, whole.Capacity, whole.Reads), (near.Status, near.Detail, near.Capacity, near.Reads));
        Assert.Equal((whole.Work.LargestBoundSlotRange, whole.Work.BoundSlotVisits), (near.Work.LargestBoundSlotRange, near.Work.BoundSlotVisits));
    }

    static Outcome Run(Case row, bool effective, MapAcquisitionWork work)
    {
        R2AcquisitionProbeSource probe = Probe(row);
        MapScopedAcquisition.Result result = effective ? MapEffectiveAcquisition.Run(probe, row.Scope, work, Context(probe, row.Pose))
            : MapScopedAcquisition.Run(probe, row.Scope, work);
        return new(result.Status, result.Detail, result.Capacity, string.Join(' ', probe.Session.ExplicitReads.Select(k =>
            (k.SurfaceId == "low" ? "" : k.SurfaceId + "/") + k.SlotX + "," + k.SlotZ)), work);
    }

    static MapEffectiveContext Context(R2AcquisitionProbeSource probe, MapEffectiveTransform? pose)
    {
        MapEffectiveContext plain = AcquisitionConformanceFixtures.Context(probe);
        return pose is { } value ? new(plain.Surfaces, new Dictionary<string, MapEffectiveTransform>
        { [MapEffectiveContext.Key(MapPrefabChildKind.Surface, "top")] = value }, probe.RootSha256) : plain;
    }

    static R2AcquisitionProbeSource Probe(Case row)
    {
        MapDocument doc = AcquisitionBoundFixtures.Document();
        AcquisitionBoundFixtures.Surface(doc, "top", MapSurfaceRole.Ceiling);
        AcquisitionBoundFixtures.Surface(doc, "thirds", MapSurfaceRole.Ceiling, Third);
        AcquisitionBoundFixtures.Surface(doc, "huge", MapSurfaceRole.Ceiling, Huge);
        for (int i = 0; i < doc.Surfaces.Refs.Count; i++)
            doc.Surfaces.Refs[i] = doc.Surfaces.Refs[i] with { Frame = doc.Surfaces.Refs[i].Frame with { RowDirection = row.Rows } };
        AcquisitionBoundFixtures.Surface(doc, "low", MapSurfaceRole.SupportFloor, Fine);
        AcquisitionBoundFixtures.Surface(doc, "high", MapSurfaceRole.SupportFloor, Fine);
        MapSurfacePatch patch = AcquisitionBoundFixtures.Patch(Anchor, 300);
        patch.Records.Add(AcquisitionBoundFixtures.Space("room"));
        patch.Records.AddRange(row.Footprints);
        AcquisitionBoundFixtures.Add(doc, patch);
        return new(doc, [Anchor]);
    }

    static MapSurfaceScope Window(float minX, float minZ, float maxX, float maxZ, MapQueryLimits? limits = null) =>
        new(WorldFrame.Origin, new Vector2(minX, minZ), new Vector2(maxX, maxZ), null, null, ScopeFixtures.AllRoles, null, limits ?? new());
    static MapPatchKey Slot(long x, long z) => new("top", x, z);
    static MapBoundRef Floor(string surface) => new(MapBoundKind.SupportFloor, surface, null);
    static MapSpaceFootprint Cells(string id, MapPatchKey lattice, params int[] cells) => new(id, new("room", Anchor), lattice,
        cells.Length == 0 ? Whole : cells, Floor("low"), new(MapBoundKind.OpenTop, null, null));
}
