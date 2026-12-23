using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileWorkloadRows;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Times each managed tile read and its native counterpart on one world, with the same questions in the same order.</summary>
[Collection("AllocSensitive")]
[Trait("Category", "Diagnostic")]
public sealed unsafe class TileReadWorkloadTests(ITestOutputHelper output)
{
    [Fact]
    public void BothSidesAnswerTheSameQuestions()
    {
        string? folder = Environment.GetEnvironmentVariable("M5_WORKLOAD_OUT"), source = Environment.GetEnvironmentVariable("M5_WORLD");
        var world = string.IsNullOrEmpty(source) ? TileWorkloadWorld.Generate() : TileWorkloadWorld.Read(source);
        using TextWriter rows = string.IsNullOrEmpty(folder) ? new StringWriter(CultureInfo.InvariantCulture) : Export(world, folder);
        using (var copy = new NativeCopy(world.Document, world.Catalogs)) new Workload(world, copy, new(rows)).Run();
        if (rows is StringWriter) output.WriteLine(rows.ToString()!);
    }

    /// <summary>Refuses a folder that already holds a run, so that no raw result is lost.</summary>
    private static StreamWriter Export(TileWorkloadWorld world, string folder)
    {
        Directory.CreateDirectory(folder);
        var rows = new StreamWriter(new FileStream(Path.Combine(folder, "tile-reads.tsv"), FileMode.CreateNew, FileAccess.Write));
        world.Write(folder);
        return rows;
    }

    /// <summary>The only code that opens or closes a native read or ends a native copy.</summary>
    private sealed class NativeCopy(TileWorldDocument document, TileWorldCatalogs catalogs) : IDisposable
    {
        internal TileWorldDocument Document => document;

        internal TileNativeRead Open() => TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        internal static TileMapRead Open(TileCollisionMap map) => TileMapMirror.Read(map);

        internal static void End(TileCollisionMap map) => map.NativeMirror?.Dispose();
        public void Dispose() => document.NativeMirror.Dispose();
    }

    private readonly record struct Held(ulong Lease, khaoz_tiles_read_context Context);

    private delegate T WorldQuery<T>(in Held held, int at);
    private delegate T MapQuery<T>(in TileMapRead read, int at);
    private delegate int HeightCall(ulong lease, khaoz_tiles_read_context* context, khaoz_tiles_height_request* request,
        khaoz_tiles_height_result* height, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);
    private delegate int RayCall(ulong lease, khaoz_tiles_read_context* context, khaoz_tiles_ray_request* request,
        khaoz_tiles_ray_hit* hit, khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal);

    /// <summary>One pass over all cases. A native kernel row holds its read open, and a native whole row opens one for each call.</summary>
    private sealed class Workload(TileWorkloadWorld world, NativeCopy copy, TileWorkloadRows rows)
    {
        private readonly TileWorldDocument _document = world.Document;
        private readonly TileWorldCatalogs _catalogs = world.Catalogs;
        private readonly RegionCoord[] _regions = [.. world.Document.Regions.Keys];
        private readonly (int X, int Z)[] _spots = world.Spots(), _deckSpots = world.DeckSpots();
        private readonly TileCollisionMap _map = TileCollisionBaker.Bake(world.Document, world.Catalogs);

        internal void Run()
        {
            Opens();
            MapOpens();
            Points();
            Placements();
            Meshes();
            Waters();
            FullBake();
            Rebake();
            Moves();
            Rays();
            Clearance();
            foreach (string channel in (string[])["height", "ground", "materials", "water", "walk", "reach", "objects", "archetypes"])
                rows.AddMissing($"{channel} channel");
            NativeCopy.End(_map);
        }

        private void Opens()
        {
            const int calls = 16;
            rows.Add("open, nothing changed", NativeSide, Open, calls, () => Of(() =>
            {
                for (int i = 0; i < calls; i++) copy.Open().Dispose();
            }));

            using var edited = new NativeCopy(world.Load(), _catalogs);
            var (x, z) = _spots[0];
            rows.Add("open, one corner edited", NativeSide, Open, 1, () =>
            {
                edited.Open().Dispose();
                edited.Document.SetCornerHeightCm(x, z, 0, (short)(edited.Document.CornerHeightCm(x, z, 0) ^ 1));
                return Of(() => edited.Open().Dispose());
            });
            rows.Add("open, first of a document", NativeSide, Open, 1, () =>
            {
                using var fresh = new NativeCopy(world.Load(), _catalogs);
                return Of(() => fresh.Open().Dispose());
            });
        }

        private void MapOpens()
        {
            const int calls = 4096;
            rows.Add("open map, nothing changed", NativeSide, Open, calls, () => Of(() =>
            {
                for (int i = 0; i < calls; i++) NativeCopy.Open(_map).Dispose();
            }));
            var tile = Standable(10, 10);
            foreach (bool first in (bool[])[false, true])
                rows.Add(first ? "open map, first of a map" : "open map, one tile edited", NativeSide, Open, 1, () =>
                {
                    var map = TileCollisionBaker.Bake(_document, _catalogs);
                    if (!first)
                    {
                        NativeCopy.Open(map).Dispose();
                        map.Or(tile.X, tile.Z, 0, TileCollisionFlags.Blocked);
                    }
                    var cost = Of(() => NativeCopy.Open(map).Dispose());
                    NativeCopy.End(map);
                    return cost;
                });
        }

        private void Points()
        {
            int calls = _spots.Length;
            TileDrawnParityTests.Point[] points = Inside(_spots), deckPoints = Inside(_deckSpots);
            Assert.Contains(OnWorld("corner", calls, i => _document.CornerHeight(_spots[i].X, _spots[i].Z, 0), Corner), height => height != 0f);
            Assert.Contains(OnWorld<float?>("bilinear", calls, i => _document.HeightAt(points[i].X, points[i].Z, 0),
                Height(points, khaoz_tiles_sample_bilinear)), height => height != 0f);
            Assert.Contains(OnWorld("drawn ground", calls,
                i => TileGroundHeight.TrySample(_document, points[i].X, points[i].Z, 0, out float height) ? height : (float?)null,
                Height(points, khaoz_tiles_sample_ground)), height => height is not null);
            Assert.Contains(OnWorld("walk height", calls,
                i => TileWalkSurfaces.TryHeightAt(_document, _catalogs, deckPoints[i].X, deckPoints[i].Z, 0, out float height) ? height : (float?)null,
                Height(deckPoints, khaoz_tiles_sample_walk_surface)), height => height is not null);
            Assert.Contains(true, OnWorld("drawable", calls, i => TileGroundTriangles.IsDrawable(_document, _spots[i].X, _spots[i].Z, 0), Drawable));

            TileDrawnParityTests.Point[] Inside((int X, int Z)[] spots) =>
                Array.ConvertAll(spots, spot => new TileDrawnParityTests.Point((spot.X + 0.3f) * _document.TileSize, -(spot.Z + 0.6f) * _document.TileSize));
        }

        private float Corner(in Held held, int at)
        {
            var context = held.Context;
            khaoz_tiles_corner_result corner;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_read_corner(held.Lease, &context, new() { x = _spots[at].X, z = _spots[at].Z },
                (byte)khaoz_tiles_corner_mode.KHAOZ_TILES_CORNER_LEGACY, &corner, &outcome, &refusal);
            Check(status, outcome, refusal);
            return corner.legacy.height_metres;
        }

        private bool Drawable(in Held held, int at)
        {
            var context = held.Context;
            byte drawable;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_is_drawable(held.Lease, &context, new() { x = _spots[at].X, z = _spots[at].Z }, &drawable, &outcome, &refusal);
            Check(status, outcome, refusal);
            return drawable != 0;
        }

        private static WorldQuery<float?> Height(TileDrawnParityTests.Point[] points, HeightCall call) => (in held, at) =>
        {
            var context = held.Context;
            var request = TileDrawnParityTests.Request(points[at]);
            khaoz_tiles_height_result height;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            Check(call(held.Lease, &context, &request, &height, &outcome, &refusal), outcome, refusal);
            return height.found != 0 ? height.height_metres : null;
        };

        /// <summary>The managed answer is the matrix alone. The native row also carries the yaw, the anchor and the footprint.</summary>
        private void Placements()
        {
            var objects = _document.Regions.Values
                .SelectMany(region => region.Objects.Select((placed, slot) => (region.Coord, Slot: (uint)slot, Placed: placed))).ToArray();
            Assert.Contains(OnWorld("placement", objects.Length,
                i => _catalogs.Archetype(objects[i].Placed.ArchetypeId) is { } archetype
                    ? TileObjectPlacement.LocalToWorld(_document, archetype, objects[i].Placed) : (Matrix4x4?)null,
                (in held, i) =>
                {
                    var context = held.Context;
                    var request = TilePlacementParityTests.Attached(objects[i].Coord, objects[i].Slot, default);
                    khaoz_tiles_placement_row row;
                    khaoz_tiles_product_outcome outcome;
                    khaoz_tiles_refusal refusal;
                    Check(khaoz_tiles_place_object(held.Lease, &context, &request, &row, &outcome, &refusal), outcome, refusal);
                    return row.resolved != 0 ? MemoryMarshal.Cast<float, Matrix4x4>(row.local_to_world)[0] : null;
                }), matrix => matrix is not null);
        }

        /// <summary>The held read builds into arrays of the final size. The whole operation builds into kept room for the largest mesh and cuts its result.</summary>
        private void Meshes()
        {
            const int most = TileRegion.TileCount * TileTriangulation.MaxTriangles * 3;
            var positions = new khaoz_tiles_vec3[most];
            var indices = new int[most];
            Assert.Contains(Compare("mesh", _regions.Length, i => TileGroundTriangles.Build(_document, _regions[i], 0),
                (expected, answers) =>
                {
                    var room = Array.ConvertAll(expected, mesh => (Positions: new khaoz_tiles_vec3[mesh.Positions.Length], Indices: new int[mesh.Indices.Length]));
                    TimeHeld("mesh", _regions.Length, held =>
                    {
                        for (int i = 0; i < room.Length; i++) Fill(held, _regions[i], room[i].Positions, room[i].Indices);
                    });
                    for (int i = 0; i < room.Length; i++) answers[i] = Cut(_regions[i], room[i].Positions, room[i].Indices, room[i].Indices.Length);
                },
                i =>
                {
                    using var read = copy.Open();
                    return Cut(_regions[i], positions, indices, Fill(Hold(read), _regions[i], positions, indices));
                },
                (mesh, other) =>
                {
                    Assert.Equal(mesh.Positions, other.Positions);
                    Assert.Equal(mesh.Indices, other.Indices);
                }), mesh => mesh.Indices.Length > 0);

            static TileGroundMesh Cut(RegionCoord region, khaoz_tiles_vec3[] positions, int[] indices, int count) =>
                new(region, 0, MemoryMarshal.Cast<khaoz_tiles_vec3, Vector3>(positions.AsSpan(0, count)).ToArray(), indices[..count]);

            static int Fill(in Held held, RegionCoord region, khaoz_tiles_vec3[] positions, int[] indices)
            {
                int status = TileMeshParityTests.Fill(held.Lease, held.Context, region, 0, positions, indices, out var counts, out var outcome, out var refusal);
                Check(status, outcome, refusal);
                return (int)counts.indices_written;
            }
        }

        /// <summary>Takes room as the mesh does, for at most one body and one rectangle on each tile.</summary>
        private void Waters()
        {
            var bodies = new khaoz_tiles_water_body[TileRegion.TileCount];
            var rectangles = new khaoz_tiles_water_rectangle[TileRegion.TileCount];
            Assert.Contains(Compare("water", _regions.Length, i => TileWaterBodies.Collect(_document, _catalogs, _regions[i], 0),
                (expected, answers) =>
                {
                    var room = Array.ConvertAll(expected, water =>
                        (Bodies: new khaoz_tiles_water_body[water.Count], Rectangles: new khaoz_tiles_water_rectangle[water.Sum(body => body.Rects.Count)]));
                    TimeHeld("water", _regions.Length, held =>
                    {
                        for (int i = 0; i < room.Length; i++) Fill(held, _regions[i], room[i].Bodies, room[i].Rectangles);
                    });
                    for (int i = 0; i < room.Length; i++) answers[i] = Cut(room[i].Bodies, room[i].Rectangles, room[i].Bodies.Length);
                },
                i =>
                {
                    using var read = copy.Open();
                    return Cut(bodies, rectangles, Fill(Hold(read), _regions[i], bodies, rectangles));
                },
                (water, other) => Assert.Equal(water.Select(Row), other.Select(Row))), water => water.Count > 0);

            static (float, string) Row(TileWaterBody body) => (body.SurfaceY, string.Join(' ', body.Rects));

            static TileWaterBody[] Cut(khaoz_tiles_water_body[] bodies, khaoz_tiles_water_rectangle[] rectangles, int count)
            {
                var water = new TileWaterBody[count];
                for (int i = 0; i < count; i++)
                {
                    var rects = new TileRect[bodies[i].rectangle_count];
                    for (int j = 0; j < rects.Length; j++)
                    {
                        var rect = rectangles[bodies[i].rectangle_offset + j];
                        rects[j] = new(rect.x, rect.z, rect.width, rect.height);
                    }
                    water[i] = new(rects, bodies[i].surface_y_metres);
                }
                return water;
            }

            static int Fill(in Held held, RegionCoord region, khaoz_tiles_water_body[] bodies, khaoz_tiles_water_rectangle[] rectangles)
            {
                int status = TileWaterParityTests.Fill(held.Lease, held.Context, region, 0, bodies, rectangles, out var counts, out var outcome, out var refusal);
                Check(status, outcome, refusal);
                return (int)counts.bodies_written;
            }
        }

        private void FullBake()
        {
            int planes = _document.PlaneCount;
            Compare("full bake", 1, _ => TileCollisionBaker.Bake(_document, _catalogs),
                (_, answers) => rows.Add("full bake", NativeSide, Kernel, 1, () =>
                {
                    using var read = copy.Open();
                    return Of(read, held => answers[0] = TileBakeAdapter.Bake(held, planes));
                }),
                _ =>
                {
                    using var read = copy.Open();
                    return TileBakeAdapter.Bake(read, planes);
                }, SameMap);
        }

        /// <summary>Blocks one open tile. Each measurement starts from a map baked before that edit, and the whole native operation opens the first read after it.</summary>
        private void Rebake()
        {
            using var edited = new NativeCopy(world.Load(), _catalogs);
            var document = edited.Document;
            var tile = Standable(10, 10);
            var settings = document.GetSettings(tile.X, tile.Z, 0);
            TileRect dirty = new(tile.X, tile.Z, 1, 1);
            TileCollisionMap map = _map;

            rows.Add("rebake", ManagedSide, Whole, 1, () =>
            {
                Start(native: false);
                return Of(() => TileCollisionBaker.Rebake(map, document, _catalogs, dirty, 0));
            });
            var expected = map;
            Assert.False(TileCollision.CanStand(expected, tile.X, tile.Z, 0));
            rows.Add("rebake", NativeSide, Kernel, 1, () =>
            {
                Start(native: true);
                using var read = edited.Open();
                return Of(read, held => TileBakeAdapter.Rebake(held, map, dirty, 0));
            });
            SameMap(expected, map);
            rows.Add("rebake", NativeSide, Whole, 1, () =>
            {
                Start(native: true);
                return Of(() =>
                {
                    using var read = edited.Open();
                    TileBakeAdapter.Rebake(read, map, dirty, 0);
                });
            });
            SameMap(expected, map);
            NativeCopy.End(map);

            void Start(bool native)
            {
                if (map != _map) NativeCopy.End(map);
                document.SetSettings(tile.X, tile.Z, 0, settings);
                map = TileCollisionBaker.Bake(document, _catalogs);
                if (native)
                {
                    edited.Open().Dispose();
                    NativeCopy.Open(map).Dispose();
                }
                document.SetSettings(tile.X, tile.Z, 0, settings | TileSettings.Blocked);
            }
        }

        private void Moves()
        {
            Assert.Contains(true, OnMap("step", _spots.Length,
                i => TileCollision.CanStep(_map, _spots[i].X, _spots[i].Z, 0, (TileDirection)(i & 7)),
                (in read, i) => read.CanStep(new(_spots[i].X, _spots[i].Z, 0), (TileDirection)(i & 7), 1)));

            const int searches = 16;
            var start = Standable(32, 32);
            TilePathfinderScratch managed = new(), native = new();
            foreach (var (name, goal, reached) in new[]
            {
                ("path, near", Standable(start.X + 3, start.Z), true), ("path, middle", Standable(start.X + 12, start.Z + 5), true),
                ("path, far", Standable(start.X + 40, start.Z - 20), true), ("path, not reached", start with { X = start.X + 5000 }, false),
            })
            {
                TileCoord[] goals = [goal];
                var path = OnMap(name, searches, _ => TilePathfinder.FindPath(_map, 0, start, goal, scratch: managed),
                    (in read, _) => TilePathAdapter.Search(read, 0, start, goals, multi: false, 1, TilePathfinder.DefaultMaxRadius, native, out _),
                    (path, other) => TilePathBridgeTests.AssertSame(path, 0, other, 0))[0];
                Assert.Equal(reached, path.Reached);
                Assert.NotEmpty(path.Tiles);
            }
        }

        private void Rays()
        {
            var rays = Enumerable.Range(0, 64).Select(i =>
            {
                var spot = _deckSpots[i * 65];
                Vector3 target = new((spot.X + 0.5f) * _document.TileSize, _document.CornerHeight(spot.X, spot.Z, 0), -(spot.Z + 0.5f) * _document.TileSize);
                Vector3 back = new((i % 8 - 3.5f) * 4f, 30f, (i / 8 - 3.5f) * 4f);
                return new TileGroundRayParityTests.Ray(target + back, Vector3.Normalize(-back));
            }).ToArray();
            Assert.Contains(OnWorld("ground ray", rays.Length, i => TileRaycast.Pick(_document, 0, rays[i].Origin, rays[i].Direction, rays[i].Limit),
                Hit(rays, khaoz_tiles_raycast_ground)), hit => hit is not null);
            Assert.Contains(OnWorld("walk ray", rays.Length,
                i => TileWalkSurfaces.Raycast(_document, _catalogs, 0, rays[i].Origin, rays[i].Direction, rays[i].Limit),
                Hit(rays, khaoz_tiles_raycast_walk_surface)), hit => hit is not null);
        }

        private static WorldQuery<TileHit?> Hit(TileGroundRayParityTests.Ray[] rays, RayCall call) => (in held, at) =>
        {
            var context = held.Context;
            var request = TileGroundRayParityTests.Request(rays[at]);
            khaoz_tiles_ray_hit hit;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            Check(call(held.Lease, &context, &request, &hit, &outcome, &refusal), outcome, refusal);
            return hit.found != 0
                ? new TileHit(hit.tile.x, hit.tile.z, hit.tile.plane, new(hit.point.x, hit.point.y, hit.point.z), hit.distance_metres) : null;
        };

        /// <summary>The whole native operation starts without a copy and ends when its copy has ended.</summary>
        private void Clearance()
        {
            var meshes = world.Meshes();
            IReadOnlyList<TileWorldIssue> expected = [], held = [], opened = [];
            rows.Add("clearance", ManagedSide, Whole, 1, () => Of(() => expected = TileWorldClearance.Check(_document, _catalogs, meshes)));
            rows.Add("clearance", NativeSide, Kernel, 1, () =>
            {
                using var read = copy.Open();
                return Of(read, read => held = TileClearanceAdapter.Check(read, meshes));
            });
            rows.Add("clearance", NativeSide, Whole, 1, () =>
            {
                var fresh = new NativeCopy(world.Load(), _catalogs);
                return Of(() =>
                {
                    using (var read = fresh.Open()) opened = TileClearanceAdapter.Check(read, meshes);
                    fresh.Dispose();
                });
            });
            var issues = TileClearanceRuleRows.Exposed(expected);
            Assert.NotEmpty(issues);
            Assert.Equal(issues, TileClearanceRuleRows.Exposed(held));
            Assert.Equal(issues, TileClearanceRuleRows.Exposed(opened));
        }

        private T[] OnWorld<T>(string name, int calls, Func<int, T> managed, WorldQuery<T> native) =>
            Compare(name, calls, managed,
                (_, answers) => TimeHeld(name, calls, held =>
                {
                    for (int i = 0; i < calls; i++) answers[i] = native(held, i);
                }),
                i =>
                {
                    using var read = copy.Open();
                    return native(Hold(read), i);
                });

        private T[] OnMap<T>(string name, int calls, Func<int, T> managed, MapQuery<T> native, Action<T, T>? same = null) =>
            Compare(name, calls, managed,
                (_, answers) => rows.Add(name, NativeSide, Kernel, calls, () =>
                {
                    using var read = NativeCopy.Open(_map);
                    return Of(read, held =>
                    {
                        for (int i = 0; i < calls; i++) answers[i] = native(held, i);
                    });
                }),
                i =>
                {
                    using var read = NativeCopy.Open(_map);
                    return native(read, i);
                }, same);

        /// <summary>Times the managed operation, the native kernel on a held read and the whole native operation, and then compares their answers.</summary>
        private T[] Compare<T>(string name, int calls, Func<int, T> managed, Action<T[], T[]> kernel, Func<int, T> whole, Action<T, T>? same = null)
        {
            T[] expected = Answers(ManagedSide, managed), held = new T[calls];
            kernel(expected, held);
            foreach (var answers in (T[][])[held, Answers(NativeSide, whole)])
                if (same is null) Assert.Equal(expected, answers);
                else foreach (var (answer, other) in expected.Zip(answers)) same(answer, other);
            return expected;

            T[] Answers(string side, Func<int, T> ask)
            {
                var answers = new T[calls];
                rows.Add(name, side, Whole, calls, () => Of(() =>
                {
                    for (int i = 0; i < calls; i++) answers[i] = ask(i);
                }));
                return answers;
            }
        }

        private void TimeHeld(string name, int calls, Action<Held> run) => rows.Add(name, NativeSide, Kernel, calls, () =>
        {
            using var read = copy.Open();
            return Of(Hold(read), run);
        });

        private static Held Hold(in TileNativeRead read) => new(read.ProductLease(out var context), context);

        // The full check of an outcome costs more than some of the calls.
        private static void Check(int status, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
        {
            if (status != (int)khaoz_status_code.KHAOZ_OK || outcome.kind != 0) TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        }

        private static void SameMap(TileCollisionMap map, TileCollisionMap other) =>
            TileMapParityTests.AssertRows(TileMapParityTests.Capture(map), TileMapParityTests.Capture(other));

        /// <summary>The nearest tile of plane 0 where a body can stand.</summary>
        private TileCoord Standable(int x, int z)
        {
            for (int reach = 0; reach < TileRegion.Size; reach++)
                for (int dz = -reach; dz <= reach; dz++)
                    for (int dx = -reach; dx <= reach; dx++)
                        if (TileCollision.CanStand(_map, x + dx, z + dz, 0)) return new(x + dx, z + dz, 0);
            throw new InvalidDataException("No open tile near the start.");
        }
    }
}
