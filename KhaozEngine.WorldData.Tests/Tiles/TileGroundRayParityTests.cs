using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native ground ray with the live pick, replays the ray steps and pins the vector rounding both share.</summary>
public sealed unsafe class TileGroundRayParityTests
{
    internal readonly record struct Ray(Vector3 Origin, Vector3 Direction, float Limit = 2000f, int Plane = 0);

    private readonly record struct Vectors(Vector3 Cross, float Dot, float LengthSquared, Vector3 Unit, Vector3 Along);

    [NativeFact]
    public void EqualCrossingVisitsZFirst()
    {
        var document = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(document);
        var underlay = document.GetOrCreateRegion(default).Planes[0].UnderlayOrAlloc();
        foreach (var (x, z) in new[] { (10, 11), (21, 10), (30, 10) }) underlay[z * TileRegion.Size + x] = 9;

        using var read = Read(document, null);
        var hit = Cast(read, document, new(new(10.5f, 0.5f, -10.5f), new(1f, -1f, -1f)), out _);
        Assert.Equal((10, 11, 0), (hit.tile.x, hit.tile.z, hit.tile.plane));
        Assert.Equal((11f, 0f, -11f), (hit.point.x, hit.point.y, hit.point.z));
        Assert.Equal(0, Cast(read, document, new(new(20.5f, 0.5f, -10.5f), new(1f, -1f, -1f)), out _).found);
        foreach (float side in (float[])[2f, -2f])
        {
            hit = Cast(read, document, new(new(30.5f, side, -10.5f), new(0f, -side, 0f)), out _);
            Assert.Equal((1, 30, 10), (hit.found, hit.tile.x, hit.tile.z));
            Assert.Equal((0f, 2f), (hit.point.y, hit.distance_metres));
        }
    }

    [NativeFact]
    public void RaysFollowTheLivePickAcrossCutsAndSeams()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        foreach (var key in (RegionCoord[])[new(-1, 0), default])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++)
            {
                plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 400 - 200);
                plane.UnderlayOrAlloc()[i] = (ushort)(i % 5);
                plane.OverlayOrAlloc()[i] = (ushort)(i % 3);
                plane.OverlayShapeOrAlloc()[i] = (byte)(i % 5);
                plane.OverlayRotationOrAlloc()[i] = (byte)(i / 7);
                plane.SettingsOrAlloc()[i] = (byte)(i % 13 == 0 ? TileSettings.NoDraw : TileSettings.Blocked);
            }
        }
        document.GetRegion(default)!.Planes[1].UnderlayOrAlloc().Fill((ushort)4);

        const int rays = 8192, eighth = 8;
        using var read = Read(document, null);
        var random = new Random(40);
        var seen = new HashSet<(int Plane, bool Found, bool FirstTile)>();
        for (int i = 0; i < rays; i++)
        {
            // Every other ray keeps to eighths of a tile, so many start on edges and run along them.
            float Near(int reach) => i % 2 == 0
                ? random.Next(-reach * eighth, reach * eighth + 1) / (float)eighth : (2f * random.NextSingle() - 1f) * reach;
            var origin = new Vector3(Near(20) * document.TileSize, Near(6), (Near(10) - 10f) * document.TileSize);
            var ray = new Ray(origin, new(Near(2), Near(1), Near(2)), i % 4 < 2 ? 40f : 4f, i / 4 % document.PlaneCount);
            var hit = Cast(read, document, ray, out _);
            bool first = hit.tile.x == TileCoordAt(origin.X, document) && hit.tile.z == TileCoordAt(-origin.Z, document);
            seen.Add((ray.Plane, hit.found != 0, hit.found != 0 && first));
        }
        Assert.Equal(3 * document.PlaneCount, seen.Count);

        static int TileCoordAt(float metres, TileWorldDocument document) => (int)MathF.Floor(metres / document.TileSize);
    }

    [Fact]
    public void VectorOperationsRoundEveryProductAndSum()
    {
        // The square of `a` rounds to `s` and is 2^-24 more, so an unrounded product leaves that term behind.
        const float a = 1f + 1f / 4096f, s = 1f + 1f / 2048f, tiny = 1f / (1 << 30);
        Assert.Equal(s, a * a);
        Assert.Equal(1f / (1 << 24), MathF.FusedMultiplyAdd(a, a, -s));

        Assert.Equal(Vector3.Zero, Evaluate(new(a, s, a), new(1f, a, 1f)).Cross);
        Assert.Equal(0u, Bits(Evaluate(new(a, -s, 0f), new(a, 1f, 0f)).Dot));
        Assert.Equal(0u, Bits(Evaluate(new(-s, a, 0f), new(1f, a, 0f)).Dot));
        Assert.Equal(0u, Bits(Evaluate(new(-s, 0f, a), new(1f, 0f, a)).Dot));
        Assert.Equal(tiny, Evaluate(new(1f, -1f, tiny), Vector3.One).Dot);
        Assert.Equal(0u, Bits(Evaluate(Vector3.One, new(-0f, -0f, -0f)).Dot));
        Assert.Equal(Vector3.Zero, Evaluate(new(-s, -s, -s), new(a, a, a), a).Along);

        var uneven = Evaluate(new(9.52f, 7.14f, 9.67f), Vector3.One);
        Assert.Equal(235.118927f, uneven.LengthSquared);
        Assert.Equal(new Vector3(0.620859265f, 0.465644419f, 0.630641699f), uneven.Unit);
        Assert.Equal(Vector3.Zero, Evaluate(new(0f, -2e19f, 0f), Vector3.One).Unit);
        Assert.True(float.IsNaN(Evaluate(Vector3.Zero, Vector3.One).Unit.X));

        // Only optimized code could merge a product and a sum.
        [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
        static Vectors Evaluate(Vector3 left, Vector3 right, float scale = 1f) =>
            new(Vector3.Cross(left, right), Vector3.Dot(left, right), left.LengthSquared(), Vector3.Normalize(left), left + right * scale);

        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        return TileWorldReplay.Run(command, worlds, TileCellsParityTests.Apply, (in read, live) => Answer(read, command, queries, live));
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live)
    {
        Assert.Equal(GroundRayOracle.RaycastOperation, command.Word(0));
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var hit = Cast(read, live, ReadRay(command, ref at), out var outcome);
            rows.Add(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : HitRows(hit));
        }
        return rows;
    }

    internal static Ray ReadRay(TileCommand command, ref int at) => new(GroundRayOracle.Vector(command, ref at),
        GroundRayOracle.Vector(command, ref at), LatticeOracle.Real(command, ref at), LatticeOracle.Next(command, ref at));

    internal static khaoz_tiles_ray_request Request(Ray ray) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_ray_request), abi_version = KHAOZ_NATIVE_ABI_VERSION, plane = ray.Plane,
        origin = Record(ray.Origin), direction = Record(ray.Direction), max_metres = ray.Limit,
    };

    internal static TileRow[] HitRows(khaoz_tiles_ray_hit hit)
    {
        bool found = hit.found != 0;
        return
        [
            new(1, TileFieldType.Bool, found ? 1u : 0u), Whole(2, hit.tile.x), Whole(3, hit.tile.z), Whole(4, hit.tile.plane),
            Real(5, hit.point.x), Real(6, hit.point.y), Real(7, hit.point.z), Real(8, hit.distance_metres),
        ];

        TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value, Present: found);
        TileRow Real(uint id, float value) => TileRow.Float(id, value) with { Present = found };
    }

    /// <summary>The native hit, compared with the live pick unless there is no document.</summary>
    internal static khaoz_tiles_ray_hit Cast(in TileVersionHold read, TileWorldDocument? live, Ray ray, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = Request(ray);
        khaoz_tiles_ray_hit hit;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_raycast_ground(lease, &context, &request, &hit, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = hit;
        if (live is not null) TileCellsParityTests.AssertLive(
            () => AssertHit(TileRaycast.Pick(live, ray.Plane, ray.Origin, ray.Direction, ray.Limit), answer), failure);
        return answer;
    }

    internal static void AssertHit(TileHit? expected, khaoz_tiles_ray_hit hit)
    {
        Assert.Equal(expected is not null, hit.found != 0);
        if (expected is not { } picked) return;
        Assert.Equal((picked.X, picked.Z, picked.Plane), (hit.tile.x, hit.tile.z, hit.tile.plane));
        Assert.Equal(TileCellsParityTests.Bits(picked.Point), TileCellsParityTests.Bits(new(hit.point.x, hit.point.y, hit.point.z)));
        Assert.Equal(BitConverter.SingleToUInt32Bits(picked.Distance), BitConverter.SingleToUInt32Bits(hit.distance_metres));
    }

    private static khaoz_tiles_vec3 Record(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };
}
