using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterBodyTraceTests
{
    const string FileName = "water-body-compile.tsv";

    [Fact]
    public void Water_bodies_publish_ordered_regions_and_the_reference_digest()
    {
        var text = new StringBuilder();
        Add("flat-open", "water", false, new());
        Add("empty-domain", "water", true, new());
        Add("unknown-medium", "lost", false, new());
        Add("pieces-before-medium", "lost", false, new(MaxPieces: 0));
        Add("footprint-before-bounds", "water", false, new(MaxFootprintCells: 0));
        Add("faces-before-emission", "water", false, new(MaxBoundFaces: 1));
        Add("triangle-cap", "water", false, new(MaxTriangles: 1));
        Add("prism-volume", "water", false, new(), occupied: true);
        Add("occupied-bound-refusal", "water", false, new(), occupied: true, upper: MapBoundKind.LegacyExteriorV1, connected: true);
        Add("occupied-retry-bound-limit", "water", false, new(MaxBoundFaces: 5, Reads: new(MaxPairChecks: 1)), occupied: true);
        Add("occupied-refinement-pair-limit", "water", false, new(Reads: new(MaxPairChecks: 1)), occupied: true);
        Add("occupied-missing-lattice", "water", false, new(), occupied: true, missingLattice: true);
        Add("room-limit-disjoint", "water", false, new(), occupied: true, overRoomLimit: true, roomTouches: false);
        Add("room-limit-touches", "water", false, new(), occupied: true, overRoomLimit: true);
        Add("room-cycle", "water", false, new(), occupied: true, cycle: true);
        for (int seed = 0; seed < 16; seed++)
        {
            var limits = (seed % 4) switch
            {
                1 => new MapWaterCompileLimits(Reads: new(MaxPairChecks: 3)),
                2 => new MapWaterCompileLimits(Reads: new(MaxRefinementVertices: 9)),
                _ => new MapWaterCompileLimits()
            };
            Add("room-seed-" + seed.ToString(CultureInfo.InvariantCulture), "water", false, limits, occupied: true, seed: seed);
        }
        string actual = text.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_BODY_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void Add(string name, string medium, bool empty, MapWaterCompileLimits limits, bool occupied = false,
            MapBoundKind upper = MapBoundKind.OpenTop, bool missingLattice = false, bool connected = false,
            bool overRoomLimit = false, bool roomTouches = true, int seed = -1, bool cycle = false)
        {
            var key = new MapPatchKey("floor", 0, 0);
            var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
            var set = new MapSurfaceSet();
            set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('a', 64)));
            int width = connected || seed >= 0 ? 2 : 1;
            int depth = seed >= 0 ? 2 : 1;
            var patch = new MapSurfacePatch
            {
                Key = key, Width = width, Depth = depth,
                Heights = Enumerable.Range(0, (width + 1) * (depth + 1))
                    .Select(i => -200 + (seed >= 0 ? (seed * 17 + i * 11) % 31 : 0)).ToArray(),
                Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), width * depth).ToArray(),
                Presence = [seed >= 0 ? 15UL : 1UL]
            };
            var space = new MapRecordRef("pond", key);
            patch.Records.Add(new MapSpaceDoc("pond", MapSpaceKind.Exterior, null, null, [], [], [], []));
            var ceiling = new MapPatchKey("roof", 0, 0);
            if (seed >= 0)
            {
                set.Refs.Add(new("roof", frame, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, null, new string('b', 64)));
                set.Patches.Add(ceiling, new MapSurfacePatch
                {
                    Key = ceiling, Width = width, Depth = depth,
                    Heights = Enumerable.Range(0, 9).Select(i => 100 + (seed % 4 == 0 ? 0 : (seed * 13 + i * 7) % 19)).ToArray(),
                    Cells = patch.Cells.ToArray(), Presence = [15]
                });
            }
            patch.Records.Add(new MapSpaceFootprint("footprint", space, missingLattice ? new("absent", 0, 0) : key,
                seed >= 0 ? [0, 1, 64, 65] : [0], new(MapBoundKind.SupportFloor, "floor", null),
                seed >= 0 ? new(MapBoundKind.Ceiling, "roof", null) : new(upper, upper == MapBoundKind.OpenTop ? null : "floor", null)));
            var room = new MapRecordRef("room", key);
            var poses = new Dictionary<string, MapEffectiveTransform>();
            if (occupied)
            {
                if (cycle)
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
            var view = occupied ? MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set,
                poses, new string('c', 64), [new MapStoreyDoc(1, "storey", "Storey", null)]),
                new MapQueryLimits(MaxRecordDepth: seed % 4 == 3 ? 0 : 8))
                : MapScopedSurfaces.CompleteView(set);
            var water = new MapWaterSet();
            water.Media.Add(new MapWaterMediumDoc("water", MapWaterMediumKind.Water, 0.75f));
            water.Bodies.Add(new MapWaterBodyDoc("pool", 0f, medium, "water-mat",
                new(frame, empty ? [] : [new(0, 0, seed >= 0 ? 2 : 1, seed >= 0 ? 2 : 1)], []), connected ? [space, room] : [space]));
            var answer = MapWaterCompiler.Compile(view, water, limits).Single();
            text.Append(name).Append('\t').Append(view.Witness.Present.Single(p => p.Key == key).Value);
            if (seed >= 0) text.Append(',').Append(view.Witness.Present.Single(p => p.Key == ceiling).Value);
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
            if (seed >= 0 && answer.Status == MapWaterCompileStatus.Complete)
            {
                var parts = MapWaterOccupiedPieces.Of(view, new(default, default), new(new(2, 1), new(2, 1)),
                    limits.Reads ?? new(), new(limits));
                var fragments = string.Join('|', parts.Select(part => part.FragmentId));
                text.Append('\t').Append(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fragments))));
            }
            text.Append('\n');
        }
    }

    static string Point(MapExactPoint p) => $"{p.X},{p.Y},{p.Z}";
}
