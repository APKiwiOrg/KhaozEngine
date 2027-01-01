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
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native drawn ground sample with the frozen one and with the C# triangles of the movement floor, and replays the drawn steps.</summary>
public sealed unsafe class TileDrawnParityTests
{
    /// <summary>A step of the drawn family that no fixture records.</summary>
    private const uint Swept = 15299;

    internal readonly record struct Point(float X, float Z, int Plane = 0);

    [NativeFact]
    public void DrawnHeightDoesNotInterpolateAcrossTheSplit()
    {
        var document = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(document);
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.UnderlayOrAlloc().Fill((ushort)9);
        plane.HeightsOrAlloc().Fill((short)25);
        foreach (var (tile, cm) in new[] { (0, 13), (1, 157), (TileRegion.Size, 211), (TileRegion.Size + 1, -42) })
            plane.HeightsOrAlloc()[tile] = (short)cm;

        using var read = Read(document, null);
        foreach (var (x, z) in new[] { (0.5f, -0.5f), (0.25f, -0.25f), (0.75f, -0.75f) })
        {
            Assert.NotEqual(document.HeightAt(x, z, 0), Sample(read, document, new(x, z), out _));
            Assert.Equal(document.HeightAt(x + 4f, z, 0), Sample(read, document, new(x + 4f, z), out _));
        }
    }

    [NativeFact]
    public void SamplesFollowTheLiveSurfaceAcrossCutsAndSeams()
    {
        uint[] Ground(int rx) => Block(rx, 0,
            Plane(Each(i => (short)((i + rx) * 7919 % 65536 - 32768)), Each(i => i % 11), Each(i => i % 3), Each(i => i % 5), Each(i => i / 7 % 256),
                Each(i => (int)(i % 13 == 0 ? TileSettings.NoDraw : TileSettings.Blocked))),
            rx == 0 ? Plane(Unset(), Filled(4), Unset(), Unset(), Unset(), Unset()) : Bare(Unset()));

        // Quarters of a tile land on the cut edges, the midpoints and the seams between tiles.
        const float tileSize = 1.3f;
        const int steps = 4, columns = 2 * TileRegion.Size * steps, rows = 3 * steps;
        var queries = new List<uint>();
        for (int i = 0; i < columns * rows; i++)
        {
            float x = (i % columns - columns / 2) / (float)steps, z = i / columns / (float)steps;
            for (int plane = 0; plane < 2; plane++) queries.AddRange([Bits(x * tileSize), Bits(-z * tileSize), Word(plane)]);
        }
        var command = TileOracleInput.Ground(Swept, Payload(DrawnOracle.GroundOperation, [Document(2, tileSize, Ground(-1), Ground(0))], [.. queries]));

        Replay(command);
        Assert.Equal(2, DrawnOracle.Evaluate(command).Where(row => row.Id == 1).Select(row => row.Bits).Distinct().Count());

        static uint[] Each(Func<int, int> value) => Filled(0, [.. Enumerable.Range(0, TileRegion.TileCount).Select(i => (uint[])[Word(i), Word(value(i))])]);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        return TileWorldReplay.Run(command, worlds, TileCellsParityTests.Apply, (in read, live) => Answer(read, command, queries, live));
    }

    private static List<TileRow[]> Answer(in TileVersionHold read, TileCommand command, int at, TileWorldDocument? live)
    {
        bool both = command.Word(0) switch
        {
            DrawnOracle.GroundOperation => false,
            DrawnOracle.BothOperation => true,
            var unknown => throw new InvalidDataException($"Unknown drawn operation {unknown}."),
        };
        var rows = new List<TileRow[]>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var point = ReadPoint(command, ref at);
            float? drawn = Sample(read, live, point, out var outcome);
            rows.Add(TileLatticeParityTests.Failure(outcome) ?? HeightRows(drawn));
            if (!both) continue;
            float? bilinear = TileLatticeParityTests.Compare(read, live, point.X, point.Z, point.Plane, out outcome);
            rows.Add(TileLatticeParityTests.Failure(outcome) ?? [TileRow.Float(3, bilinear.GetValueOrDefault())]);
        }
        return rows;
    }

    internal static Point ReadPoint(TileCommand command, ref int at) =>
        new(LatticeOracle.Real(command, ref at), LatticeOracle.Real(command, ref at), LatticeOracle.Next(command, ref at));

    internal static TileRow[] HeightRows(float? height) =>
        [new(1, TileFieldType.Bool, height is null ? 0u : 1u), TileRow.Float(2, height.GetValueOrDefault())];

    internal static khaoz_tiles_height_request Request(Point point) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_height_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        world_x = point.X, world_z = point.Z, plane = point.Plane,
    };

    /// <summary>The native height or null for a miss, compared with the movement floor unless there is no document.</summary>
    internal static float? Sample(in TileVersionHold read, TileWorldDocument? live, Point point, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = Request(point);
        khaoz_tiles_height_result height;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_sample_ground(lease, &context, &request, &height, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        float? answer = height.found != 0 ? height.height_metres : null;
        if (live is not null) TileCellsParityTests.AssertLive(() => Assert.Equal(HeightRows(MovementFloor(live, point)), HeightRows(answer)), failure);
        if (answer is null) Assert.Equal(0u, BitConverter.SingleToUInt32Bits(height.height_metres));
        return answer;
    }

    private static float? MovementFloor(TileWorldDocument live, Point point)
    {
        float x = TileWorldSpace.TileX(point.X, live.TileSize), z = TileWorldSpace.TileZ(point.Z, live.TileSize);
        if ((uint)point.Plane >= (uint)live.PlaneCount || !(MathF.Min(x, z) >= int.MinValue && MathF.Max(x, z) < (float)int.MaxValue)) return null;
        int tileX = (int)MathF.Floor(x), tileZ = (int)MathF.Floor(z);
        Span<DrawnGroundTriangle> triangles = stackalloc DrawnGroundTriangle[TileTriangulation.MaxTriangles];
        int count = DrawnGroundTriangle.Describe(live, tileX, tileZ, point.Plane, triangles);
        int selected = DrawnGroundTriangle.Select(triangles[..count], new Vector2(x - tileX, z - tileZ), out Vector3 weights);
        return selected < 0 ? null : triangles[selected].Height(weights);
    }
}
