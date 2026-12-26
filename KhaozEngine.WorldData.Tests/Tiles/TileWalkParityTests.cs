using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileDrawnParityTests;
using static KhaozEngine.Tests.WorldData.TileGroundRayParityTests;
using static KhaozEngine.Tests.WorldData.TileKeyedCatalogs;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native walk surface queries with the live TileWalkSurfaces, and replays the walk query steps.</summary>
public sealed unsafe class TileWalkParityTests
{
    private const float W0cOffset = -53.3690071105957f;

    private static readonly Vector3 Down = new(0f, -1f, 0f);

    [NativeFact]
    public void WalkRayKeepsTheNearestCoveredPoint()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        using var mirror = document.StartNativeMirror();
        var region = document.GetOrCreateRegion(default);
        region.Planes[0].HeightsOrAlloc().Fill((short)50);
        region.Objects.AddRange([Deck(9, "l", 10), Deck(2, "h", 10), Deck(7, "h", 14), Deck(3, "l", 14), Deck(5, "l", 18), Deck(8, "l", 22), Deck(4, "l", 22)]);
        var catalogs = Load(['l', 'h']);
        catalogs.Archetypes["l"].WalkSurfaces = [new() { Height = 1f }];
        catalogs.Archetypes["h"].WalkSurfaces = [new() { Height = 3f }];

        using var read = Read(document, catalogs);
        foreach (float limit in (float[])[10f, float.PositiveInfinity])
            foreach (var (tileX, distance) in new[] { (10, 6.5f), (14, 6.5f), (18, 8.5f), (22, 8.5f) })
            {
                var hit = Cast(read, document, catalogs, new(new(tileX + 0.5f, 10f, -10.5f), Down, limit), out _);
                Assert.Equal((1, distance), (hit.found, hit.distance_metres));
                Assert.Equal((tileX, 10, 0), (hit.tile.x, hit.tile.z, hit.tile.plane));
                Assert.Equal((tileX + 0.5f, 10f - distance, -10.5f), (hit.point.x, hit.point.y, hit.point.z));
            }

        static TileObject Deck(int id, string archetype, int x) => new() { Id = id, ArchetypeId = archetype, X = x, Z = 10 };
    }

    [NativeFact]
    public void QueriesFollowTheLiveSurfacesAcrossTurnsAndSeams()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var mirror = document.StartNativeMirror();
        RegionCoord[] regions = [default, new(-1, 0), new(0, -1), new(-1, -1)];
        foreach (var key in regions)
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 300 - 150);
        }
        // The heights of the last region end in its middle, and its objects stand on both sides of that row.
        var cut = document.GetRegion(regions[^1])!;
        cut.Planes[0].Heights = new(cut.Planes[0].Heights!.ToArray()[..(40 * TileRegion.Size)]);

        (int SizeX, int SizeZ, float Offset)[] shapes = [(2, 1, 0f), (3, 2, W0cOffset), (1, 1, 45f), (4, 1, 90f)];
        var catalogs = Load(['a', 'b', 'c', 'd']);
        for (int i = 0; i < shapes.Length; i++)
        {
            var archetype = catalogs.Archetypes[Id('a' + i)!];
            (archetype.SizeX, archetype.SizeZ, archetype.YawOffsetDegrees) = shapes[i];
            archetype.WalkSurfaces = [null!, new() { Height = i * 0.7f, MinX = -3f + i }, new() { Height = 2f - i, MaxZ = 1.5f, MaxX = i == 2 ? float.NaN : null }];
        }
        string[] keys = ["a", "b", "c", "d", "q"];
        for (int i = 0; i < 160; i++)
            document.GetRegion(regions[i % 4])!.Objects.Add(new()
            {
                Id = 200 - i, ArchetypeId = keys[i % keys.Length], X = i * 7 % 50 - 25, Z = i * 11 % 50 - 25, Plane = i % 3 == 0 ? 1 : 0, Rotation = i % 7 - 3,
            });

        const int queries = 4096;
        var random = new Random(53);
        var seen = new HashSet<(string Query, int Plane, string Answer)>();
        using var read = Read(document, catalogs);
        for (int i = 0; i < queries; i++)
        {
            float Near(float reach) => (2f * random.NextSingle() - 1f) * reach;
            int plane = i % 2;
            var point = new Vector3(Near(40f), Near(4f) + 3f, Near(40f));
            float? height = Sample(read, document, catalogs, new(point.X, point.Z, plane), out var outcome);
            seen.Add(("height", plane, outcome.kind != 0 ? "failure" : height is null ? "miss" : "answer"));
            var hit = Cast(read, document, catalogs, new(point, new(Near(1f), Near(1f) - 0.8f, Near(1f)), i % 3 == 0 ? 3f : 40f, plane), out outcome);
            seen.Add(("ray", plane, outcome.kind != 0 ? "failure" : hit.found == 0 ? "miss" : "answer"));
        }
        Assert.Equal(12, seen.Count);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var scenes = WalkRowsOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, (document, scene) => catalogs = TileWalkRowsParityTests.Apply(document, scene, catalogs),
            (in read, live) => Answer(read, command, queries, live, catalogs), () => catalogs);
    }

    private static List<TileRow> Answer(in TileNativeRead read, TileCommand command, int at, TileWorldDocument? live, TileWorldCatalogs catalogs)
    {
        bool sample = command.Word(0) switch
        {
            WalkOracle.SampleOperation => true,
            WalkOracle.RaycastOperation => false,
            var unknown => throw new InvalidDataException($"Unknown walk operation {unknown}."),
        };
        var rows = new List<TileRow>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            khaoz_tiles_product_outcome outcome;
            var answer = sample ? HeightRows(Sample(read, live, catalogs, ReadPoint(command, ref at), out outcome))
                : HitRows(Cast(read, live, catalogs, ReadRay(command, ref at), out outcome));
            rows.AddRange(TileLatticeParityTests.Failure(outcome) ?? answer);
        }
        return rows;
    }

    /// <summary>The native height or null for a miss, compared with the live query unless there is no document.</summary>
    internal static float? Sample(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs catalogs, Point point, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = Request(point);
        khaoz_tiles_height_result height;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_sample_walk_surface(lease, &context, &request, &height, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = height;
        if (live is not null) TileCellsParityTests.AssertLive(() =>
        {
            Assert.Equal(TileWalkSurfaces.TryHeightAt(live, catalogs, point.X, point.Z, point.Plane, out float expected), answer.found != 0);
            Assert.Equal(TileRow.Float(0, expected), TileRow.Float(0, answer.height_metres));
        }, failure);
        return answer.found != 0 ? answer.height_metres : null;
    }

    /// <summary>The native hit, compared with the live query unless there is no document.</summary>
    internal static khaoz_tiles_ray_hit Cast(in TileNativeRead read, TileWorldDocument? live, TileWorldCatalogs catalogs, Ray ray, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = Request(ray);
        khaoz_tiles_ray_hit hit;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_raycast_walk_surface(lease, &context, &request, &hit, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = hit;
        if (live is not null) TileCellsParityTests.AssertLive(
            () => AssertHit(TileWalkSurfaces.Raycast(live, catalogs, ray.Plane, ray.Origin, ray.Direction, ray.Limit), answer), failure);
        return answer;
    }
}
