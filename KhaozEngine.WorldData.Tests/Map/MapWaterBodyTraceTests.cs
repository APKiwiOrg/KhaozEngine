using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterBodyTraceTests
{
    const string FileName = "water-body-compile.tsv";

    enum Fixture
    {
        Ordinary, ReadGap, Ancestor, Disjoint, Unproven, ContourRefusal, AboveRoof, BelowFloor, ChildFootprint, PosedOpening
    }

    enum RoomFault
    {
        None, EqualHeights, TurnedReversedHeights, MissingStorey, ForeignStorey, WrongKind, MissingParent, MissingSpace
    }

    [Fact]
    public void Water_bodies_publish_ordered_regions_and_the_reference_digest()
    {
        var text = new StringBuilder();
        AppendCase(text, "flat-open", "water", false, new());
        AppendCase(text, "empty-domain", "water", true, new());
        AppendCase(text, "unknown-medium", "lost", false, new());
        AppendCase(text, "pieces-before-medium", "lost", false, new(MaxPieces: 0));
        AppendCase(text, "footprint-before-bounds", "water", false, new(MaxFootprintCells: 0));
        AppendCase(text, "faces-before-emission", "water", false, new(MaxBoundFaces: 1));
        AppendCase(text, "triangle-cap", "water", false, new(MaxTriangles: 1));
        AppendCase(text, "prism-volume", "water", false, new(), occupied: true);
        AppendCase(text, "occupied-bound-refusal", "water", false, new(), occupied: true, upper: MapBoundKind.LegacyExteriorV1, connected: true);
        AppendCase(text, "occupied-retry-bound-limit", "water", false, new(MaxBoundFaces: 5, Reads: new(MaxPairChecks: 1)), occupied: true);
        AppendCase(text, "occupied-refinement-pair-limit", "water", false, new(Reads: new(MaxPairChecks: 1)), occupied: true);
        AppendCase(text, "occupied-missing-lattice", "water", false, new(), occupied: true, missingLattice: true);
        AppendCase(text, "room-limit-disjoint", "water", false, new(), occupied: true, overRoomLimit: true, roomTouches: false);
        AppendCase(text, "room-limit-touches", "water", false, new(), occupied: true, overRoomLimit: true);
        AppendCase(text, "room-cycle", "water", false, new(), occupied: true, cycle: true);
        for (int seed = 0; seed < 16; seed++)
        {
            var limits = (seed % 4) switch
            {
                1 => new MapWaterCompileLimits(Reads: new(MaxPairChecks: 3)),
                2 => new MapWaterCompileLimits(Reads: new(MaxRefinementVertices: 9)),
                _ => new MapWaterCompileLimits()
            };
            AppendCase(text, "room-seed-" + seed.ToString(CultureInfo.InvariantCulture), "water", false, limits, occupied: true, seed: seed);
        }
        AppendCase(text, "unavailable-patch-before-bound-gap", "water", false, new(), fixture: Fixture.ReadGap);
        AppendCase(text, "nested-cover-ancestor-boundaries", "water", false, new(), occupied: true, seed: 0, fixture: Fixture.Ancestor);
        AppendCase(text, "disconnected-covers", "water", false, new(), fixture: Fixture.Disjoint);
        AppendCase(text, "unproven-covers", "water", false, new(), fixture: Fixture.Unproven);
        AppendCase(text, "contours-before-refused-bound", "water", false, new(Reads: new(MaxSourceFacesPerBound: 2)),
            fixture: Fixture.ContourRefusal);
        AppendCase(text, "room-above-roof", "water", false, new(), occupied: true, seed: 0, fixture: Fixture.AboveRoof);
        AppendCase(text, "room-below-floor", "water", false, new(), occupied: true, seed: 0, fixture: Fixture.BelowFloor);
        AppendCase(text, "child-footprint-first", "water", false, new(), occupied: true, seed: 0, fixture: Fixture.ChildFootprint);
        AppendCase(text, "posed-opening-crosses-cell", "water", false, new(), occupied: true, seed: 0, fixture: Fixture.PosedOpening);
        AppendCase(text, "room-equal-heights", "water", false, new(MaxFootprintCells: 0), occupied: true, fault: RoomFault.EqualHeights);
        AppendCase(text, "room-turned-reversed-heights", "water", false, new(), occupied: true, fault: RoomFault.TurnedReversedHeights);
        AppendCase(text, "room-missing-storey", "water", false, new(), occupied: true, fault: RoomFault.MissingStorey);
        AppendCase(text, "room-foreign-storey", "water", false, new(), occupied: true, fault: RoomFault.ForeignStorey);
        AppendCase(text, "room-wrong-kind", "water", false, new(), occupied: true, fault: RoomFault.WrongKind);
        AppendCase(text, "room-missing-parent", "water", false, new(), occupied: true, fault: RoomFault.MissingParent);
        AppendCase(text, "room-missing-space", "water", false, new(), occupied: true, fault: RoomFault.MissingSpace);
        Match(FileName, text);
    }

    [Fact]
    public void Occupied_water_reports_and_hashes_its_long_cut_refusal()
    {
        var text = new StringBuilder();
        AppendCase(text, "occupied-long-cuts", "water", false, new(), occupied: true, longCuts: true);
        Match("water-body-clip-work.tsv", text);
    }

    static void Match(string filename, StringBuilder text)
    {
        string actual = text.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_BODY_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, filename), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", filename)), actual);
    }

    static void AppendCase(StringBuilder text, string name, string medium, bool empty, MapWaterCompileLimits limits, bool occupied = false,
        MapBoundKind upper = MapBoundKind.OpenTop, bool missingLattice = false, bool connected = false,
        bool overRoomLimit = false, bool roomTouches = true, int seed = -1, bool cycle = false, Fixture fixture = Fixture.Ordinary, bool longCuts = false,
        RoomFault fault = RoomFault.None)
    {
        var key = new MapPatchKey("floor", 0, 0);
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
        int width = fixture == Fixture.ContourRefusal ? 4 : connected || seed >= 0 ? 2 : 1;
        int depth = seed >= 0 ? 2 : 1;
        var patch = new MapSurfacePatch
        {
            Key = key, Width = width, Depth = depth,
            Heights = Enumerable.Range(0, (width + 1) * (depth + 1))
                .Select(i => -200 + (seed >= 0 ? (seed * 17 + i * 11) % 31 : 0)).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), width * depth).ToArray(),
            Presence = [seed >= 0 || fixture == Fixture.ContourRefusal ? 15UL : 1UL]
        };
        if (fixture == Fixture.ContourRefusal)
            patch.EdgeSubdivisions.Add(new(2, 0, MapCellEdge.South, 2));
        var space = new MapRecordRef("pond", key);
        patch.Records.Add(new MapSpaceDoc("pond", MapSpaceKind.Exterior, null, null, [], [], [], []));
        var ceiling = new MapPatchKey("roof", 0, 0);
        bool hasRoof = seed >= 0 || fixture is Fixture.ReadGap or Fixture.ContourRefusal;
        bool storedRoof = hasRoof && fixture != Fixture.ReadGap;
        if (hasRoof)
            set.Refs.Add(new("roof", frame, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, new string('b', 64)));
        if (storedRoof)
        {
            var roof = new MapSurfacePatch
            {
                Key = ceiling, Width = width, Depth = depth,
                Heights = fixture switch
                {
                    Fixture.ContourRefusal => Enumerable.Range(0, 2 * (width + 1)).Select(i => i <= width ? 0 : 100).ToArray(),
                    Fixture.AboveRoof => Enumerable.Range(0, 9).Select(i => i % 3 == 0 ? 100 : 300).ToArray(),
                    _ => Enumerable.Range(0, 9).Select(i => 100 + (seed % 4 == 0 ? 0 : (seed * 13 + i * 7) % 19)).ToArray()
                },
                Cells = patch.Cells.ToArray(),
                Presence = fixture == Fixture.PosedOpening ? [14] : patch.Presence.ToArray()
            };
            if (fixture == Fixture.PosedOpening)
                roof.Records.Add(new MapHorizontalOpening("lip", ceiling, [0]));
            set.Patches.Add(ceiling, roof);
        }
        var floorBound = new MapBoundRef(MapBoundKind.SupportFloor, "floor", null);
        var ceilingBound = fixture == Fixture.PosedOpening
            ? new MapBoundRef(MapBoundKind.HorizontalOpening, null, new("lip", ceiling))
            : hasRoof ? new MapBoundRef(MapBoundKind.Ceiling, "roof", null)
            : new MapBoundRef(upper, upper == MapBoundKind.OpenTop ? null : "floor", null);
        patch.Records.Add(new MapSpaceFootprint("footprint", space, missingLattice ? new("absent", 0, 0) : key,
            fixture == Fixture.ContourRefusal ? [0, 2, 3] : seed >= 0 ? [0, 1, 64, 65] : [0], floorBound, ceilingBound));
        bool stacked = fixture is Fixture.AboveRoof or Fixture.BelowFloor;
        var highFloor = new MapPatchKey("high-floor", 0, 0);
        var highRoof = new MapPatchKey("high-roof", 0, 0);
        if (stacked)
        {
            AddBound(highFloor, MapSurfaceRole.SupportFloor, 200, 'd');
            AddBound(highRoof, MapSurfaceRole.Ceiling, 300, 'e');
            patch.Records.Add(new MapSpaceFootprint("upper-band", space, key, [0],
                new(MapBoundKind.SupportFloor, highFloor.SurfaceId, null), new(MapBoundKind.Ceiling, highRoof.SurfaceId, null)));
        }

        void AddBound(MapPatchKey boundKey, MapSurfaceRole role, int height, char digest)
        {
            set.Refs.Add(new(boundKey.SurfaceId, frame, role, MapPresencePolicy.Native, null, null, new string(digest, 64)));
            set.Patches.Add(boundKey, new MapSurfacePatch
            {
                Key = boundKey, Width = width, Depth = depth,
                Heights = fixture == Fixture.BelowFloor && role == MapSurfaceRole.SupportFloor
                    ? Enumerable.Range(0, patch.Heights.Length).Select(i => i % 3 == 0 ? -50 : 150).ToArray()
                    : Enumerable.Repeat(height, patch.Heights.Length).ToArray(),
                Cells = patch.Cells.ToArray(), Presence = patch.Presence.ToArray()
            });
        }

        var room = new MapRecordRef("room", key);
        var poses = new Dictionary<string, MapEffectiveTransform>();
        if (fixture is Fixture.Disjoint or Fixture.Unproven)
            patch.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Cave, null, null, [], [], [], []));
        var ghostKey = new MapPatchKey("floor", 1, 0);
        if (fixture == Fixture.ReadGap)
        {
            var ghost = new MapSurfacePatch
            {
                Key = ghostKey, Width = 1, Depth = 1, Heights = patch.Heights.ToArray(),
                Cells = patch.Cells.ToArray(), Presence = [1]
            };
            ghost.Records.Add(new MapSpaceDoc("ghost", MapSpaceKind.Exterior, null, null, [], [], [], []));
            set.Patches.Add(ghostKey, ghost);
        }
        if (occupied)
        {
            if (fixture == Fixture.PosedOpening)
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "roof"), new(0.25, 0, 0, 0, 1));
            else if (fixture == Fixture.ChildFootprint)
            {
                patch.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Cave, space, null, [], [], [], []));
                patch.Records.Add(new MapSpaceFootprint("early-footprint", room, key, [0], floorBound, ceilingBound));
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.WaterBody, "pool"), new(0, 0, 0, 0, 1));
            }
            else if (fixture is Fixture.AboveRoof or Fixture.BelowFloor)
            {
                var range = fixture == Fixture.AboveRoof ? (2.25f, 2.75f) : (-1.5f, 0.5f);
                Room(room, space, "volume", new(frame, [new(0, 0, 1, 1)], []), range.Item1, range.Item2);
            }
            else if (fault != RoomFault.None)
            {
                var parent = fault is RoomFault.MissingParent or RoomFault.MissingSpace ? new("absent-parent", key) : space;
                if (fault != RoomFault.MissingSpace)
                    patch.Records.Add(new MapSpaceDoc(room.Id, fault == RoomFault.WrongKind ? MapSpaceKind.Cave : MapSpaceKind.Room,
                        parent, null, [], [], [], []));
                float lower = fault == RoomFault.TurnedReversedHeights ? 1f : -0.5f;
                float upperY = fault == RoomFault.EqualHeights ? lower : 0.5f;
                patch.Records.Add(new MapPrismDomain("volume", 1, room, parent, "", "storey", new(frame, [new(0, 0, 1, 1)], []), lower, upperY));
                if (fault == RoomFault.TurnedReversedHeights)
                    poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Record, "volume"), new(0.0625, 0.25, 0.0625, 0.03125, 1));
                if (fault is RoomFault.MissingStorey or RoomFault.ForeignStorey or RoomFault.WrongKind or RoomFault.MissingParent)
                    poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.WaterBody, "pool"), new(0, 0, 0, 0, 1));
            }
            else if (longCuts)
            {
                var fine = frame with { CellUnitMetres = new(1, 1 << 22) };
                var nested = new MapRecordRef("nested-room", key);
                Room(room, space, "volume", new(fine, [], [Outline(512, 262_144, 1_310_720)]), -1f, 1f);
                Room(nested, room, "nested-volume", new(fine, [], [Outline(504, 327_680, 1_245_184)]), -0.5f, 0.5f);
            }
            else if (cycle)
            {
                var peer = new MapRecordRef("peer", key);
                var shape = new MapWaterDomainDoc(frame, [new(0, 0, 1, 1)], []);
                Room(room, peer, "volume", shape, -0.5f, 0.5f);
                Room(peer, room, "peer-volume", shape, -0.5f, 0.5f);
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.WaterBody, "pool"), new(0, 0, 0, 0, 1));
            }
            else if (seed >= 0)
            {
                var half = frame with { CellUnitMetres = new(1, 2) };
                Room(room, space, "volume", new(half, [new(1, 1, 4, 3), new(1, 3, 4, 4)], []), -1.5f, 1f);
                Room(new("nested", key), room, "nested-volume", new(half, [new(1, 2, 3, 3)], []), -1f, 0.5f);
                Room(new("peer", key), space, "peer-volume", new(half, [new(0, 0, 1, 2)], []), -1.75f, 0.25f);
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Record, "nested-volume"),
                    new(0.0625, 0.0625, 0.0625, seed % 2 == 0 ? 0.03125 : 0, 1));
            }
            else
            {
                var start = roomTouches ? 0 : 12;
                Room(room, space, "volume", new(frame, [new(start, 0, start + 1, 1)], []), -0.5f, 0.5f);
                if (overRoomLimit)
                    for (int i = 0; i < MapMembershipWorkLimit.Rooms; i++)
                    {
                        var label = i.ToString(CultureInfo.InvariantCulture);
                        Room(new("room-far-" + label, key), space, "volume-far-" + label,
                            new(frame, [new(16, 0, 17, 1)], []), -0.5f, 0.5f);
                    }
            }
        }

        void Room(MapRecordRef id, MapRecordRef parent, string volume, MapWaterDomainDoc domain, float lower, float top)
        {
            patch.Records.Add(new MapSpaceDoc(id.Id, MapSpaceKind.Room, parent, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain(volume, 1, id, parent, "", "storey", domain, lower, top));
        }
        if (connected)
        {
            patch.Records.Add(new MapHorizontalOpening("opening", key, [1]));
            patch.Records.Add(new MapVerticalLink("link", space, room, [new("opening", key)], [], []));
        }
        set.Patches.Add(key, patch);
        var source = fixture is Fixture.ReadGap or Fixture.Unproven
            ? MapDocumentSurfaceSource.Capture(new MapDocument { Bounds = new() { MaxX = 65, MaxZ = 1 }, Surfaces = set }) : null;
        var view = source is not null ? MapScopedSurfaces.Acquire(source,
            new(WorldFrame.Origin, new(0, 0), new(1, 1), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()), [])
            : occupied ? MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set,
                poses, new string('c', 64), fault == RoomFault.MissingStorey ? [] :
                    [new MapStoreyDoc(1, "storey", "Storey", fault == RoomFault.ForeignStorey ? "foreign" : null)]),
                new MapQueryLimits(MaxRecordDepth: seed % 4 == 3 ? 0 : 8))
            : MapScopedSurfaces.CompleteView(set);
        var water = new MapWaterSet();
        water.Media.Add(new MapWaterMediumDoc("water", MapWaterMediumKind.Water, 0.75f));
        MapRecordRef[] covers = fixture switch
        {
            Fixture.ReadGap => [space, new("ghost", ghostKey)],
            Fixture.Ancestor => [new("nested", key)],
            Fixture.Disjoint or Fixture.Unproven => [space, room],
            _ => connected ? [space, room] : [space]
        };
        var domain = fixture == Fixture.Ancestor
            ? new MapWaterDomainDoc(frame with { CellUnitMetres = new(1, 16) }, [new(12, 19, 13, 20)], [])
            : new MapWaterDomainDoc(frame, empty ? [] : [new(0, 0, fixture == Fixture.ContourRefusal ? 4 : seed >= 0 ? 2 : 1, depth)], []);
        water.Bodies.Add(new MapWaterBodyDoc("pool", 0f, medium, "water-mat", domain, covers));
        var answer = MapWaterCompiler.Compile(view, water, limits).Single();
        text.Append(name).Append('\t').Append(view.Witness.Present.Single(p => p.Key == key).Value);
        if (storedRoof) text.Append(',').Append(view.Witness.Present.Single(p => p.Key == ceiling).Value);
        if (stacked)
            foreach (var bound in new[] { highFloor, highRoof })
                text.Append(',').Append(view.Witness.Present.Single(p => p.Key == bound).Value);
        text.Append('\t');
        text.Append(answer.Status).Append('\t').Append(answer.Detail ?? "-").Append('\t').Append(answer.Digest).Append('\t');
        text.Append(answer.DeepestBedY is { } bed ? BitConverter.SingleToUInt32Bits(bed).ToString("x8", CultureInfo.InvariantCulture) : "-").Append('\t');
        var finding = answer.Finding;
        text.Append(finding is null ? "-" : ((int)finding.Reason).ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(finding?.OwnerId ?? "-").Append(',').Append(finding?.Budget ?? "-").Append(',')
            .Append(finding?.ActualCount?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(',')
            .Append(finding?.Limit?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(',')
            .Append(finding?.SurfaceId ?? "-").Append('\t');
        var work = answer.Work;
        text.Append(work.Pieces).Append(',').Append(work.PieceVertices).Append(',').Append(work.FootprintRects).Append(',')
            .Append(work.FootprintCells).Append(',').Append(work.BoundReads).Append(',').Append(work.UpperFaces).Append(',')
            .Append(work.LowerFaces).Append(',').Append(work.PairChecks).Append(',').Append(work.Triangles).Append(',')
            .Append(work.BoundSlots).Append(',').Append(work.BoundCells);
        foreach (var region in answer.Regions)
        {
            text.Append('|').Append(region.SpaceId).Append(',').Append(region.Kind);
            foreach (var triangle in region.Triangles)
                text.Append(':').Append(Point(triangle.A)).Append(';').Append(Point(triangle.B)).Append(';').Append(Point(triangle.C));
        }
        if (fixture == Fixture.ContourRefusal)
            text.Append('\t').Append(answer.ClosedContours.Count);
        if (seed >= 0 && fixture is not (Fixture.Ancestor or Fixture.PosedOpening) && answer.Status == MapWaterCompileStatus.Complete)
        {
            var parts = MapWaterOccupiedPieces.Of(view, new(default, default), new(new(2, 1), new(2, 1)),
                limits.Reads ?? new(), new(limits));
            var fragments = string.Join('|', parts.Select(part => part.FragmentId));
            text.Append('\t').Append(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fragments))));
        }
        if (fault is RoomFault.EqualHeights or RoomFault.TurnedReversedHeights)
        {
            Assert.NotNull(finding);
            text.Append('\t').Append(FormattableString.Invariant(
                $"{finding.RecordId},{finding.SpaceId},{finding.FieldPath},{(int?)finding.ResolutionStatus},{finding.ActualNumber},{finding.MinimumNumber},{finding.MaximumNumber}"));
        }
        if (longCuts)
        {
            Assert.Equal(MapWaterCompileStatus.CapacityExceeded, answer.Status);
            var capacity = Assert.IsType<MapSceneCapacity>(answer.Capacity);
            Assert.Equal("MaxOccupiedClipWork", capacity.LimitName);
            text.Append('\t').Append(FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}"));
        }
        text.Append('\n');
    }

    static MapWaterRing Outline(int radius, int bottom, int top)
    {
        const int center = 3_145_728, stride = 512;
        var points = new List<MapLatticeAddress>(2 * radius + 3);
        for (int step = -radius; step <= radius; step++)
            points.Add(MapLatticeAddress.Corner(center + step * stride, bottom + step * step));
        points.Add(MapLatticeAddress.Corner(center + radius * stride, top));
        points.Add(MapLatticeAddress.Corner(center - radius * stride, top));
        return new(points);
    }

    static string Point(MapExactPoint p) => $"{p.X},{p.Y},{p.Z}";
}
