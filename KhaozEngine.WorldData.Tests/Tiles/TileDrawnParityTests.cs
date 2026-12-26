using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native drawn ground sample with the live one, and replays the drawn steps.</summary>
public sealed unsafe class TileDrawnParityTests
{
    internal readonly record struct Point(float X, float Z, int Plane = 0);

    [NativeFact]
    public void DrawnHeightDoesNotInterpolateAcrossTheSplit()
    {
        var document = new TileWorldDocument();
        using var mirror = document.StartNativeMirror();
        var plane = document.GetOrCreateRegion(default).Planes[0];
        Array.Fill(plane.UnderlayOrAlloc(), (ushort)9);
        Array.Fill(plane.HeightsOrAlloc(), (short)25);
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
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var mirror = document.StartNativeMirror();
        foreach (var key in (RegionCoord[])[new(-1, 0), default])
        {
            var plane = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++)
            {
                plane.HeightsOrAlloc()[i] = (short)((i + key.Rx) * 7919 % 65536 - 32768);
                plane.UnderlayOrAlloc()[i] = (ushort)(i % 11);
                plane.OverlayOrAlloc()[i] = (ushort)(i % 3);
                plane.OverlayShapeOrAlloc()[i] = (byte)(i % 5);
                plane.OverlayRotationOrAlloc()[i] = (byte)(i / 7);
                plane.SettingsOrAlloc()[i] = (byte)(i % 13 == 0 ? TileSettings.NoDraw : TileSettings.Blocked);
            }
        }
        Array.Fill(document.GetRegion(default)!.Planes[1].UnderlayOrAlloc(), (ushort)4);

        // Quarters of a tile land on the cut edges, the midpoints and the seams between tiles.
        const int steps = 4, columns = 2 * TileRegion.Size * steps, rows = 3 * steps;
        using var read = Read(document, null);
        var answers = new HashSet<bool>();
        for (int i = 0; i < columns * rows; i++)
        {
            float x = (i % columns - columns / 2) / (float)steps, z = i / columns / (float)steps;
            for (int plane = 0; plane < document.PlaneCount; plane++)
                answers.Add(Sample(read, document, new(x * document.TileSize, -z * document.TileSize, plane), out _) is not null);
        }
        Assert.Equal(2, answers.Count);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        return TileWorldReplay.Run(command, worlds, TileCellsParityTests.Apply, (in read, live) => Answer(read, command, queries, live));
    }

    private static List<TileRow> Answer(in TileNativeRead read, TileCommand command, int at, TileWorldDocument? live)
    {
        bool both = command.Word(0) switch
        {
            DrawnOracle.GroundOperation => false,
            DrawnOracle.BothOperation => true,
            var unknown => throw new InvalidDataException($"Unknown drawn operation {unknown}."),
        };
        var rows = new List<TileRow>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            var point = ReadPoint(command, ref at);
            float? drawn = Sample(read, live, point, out var outcome);
            rows.AddRange(TileLatticeParityTests.Failure(outcome) ?? HeightRows(drawn));
            if (!both) continue;
            float? bilinear = TileLatticeParityTests.Compare(read, live, point.X, point.Z, point.Plane, out outcome);
            rows.AddRange(TileLatticeParityTests.Failure(outcome) ?? [TileRow.Float(3, bilinear.GetValueOrDefault())]);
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

    /// <summary>The native height or null for a miss, compared with the live sample unless there is no document.</summary>
    internal static float? Sample(in TileNativeRead read, TileWorldDocument? live, Point point, out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = Request(point);
        khaoz_tiles_height_result height;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_sample_ground(lease, &context, &request, &height, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        var answer = height;
        if (live is not null) TileCellsParityTests.AssertLive(() => LiveSample(live, point, answer), failure);
        if (answer.found != 0) return answer.height_metres;
        Assert.Equal(0u, BitConverter.SingleToUInt32Bits(answer.height_metres));
        return null;
    }

    private static void LiveSample(TileWorldDocument live, Point point, khaoz_tiles_height_result height)
    {
        Assert.Equal(TileGroundHeight.TrySample(live, point.X, point.Z, point.Plane, out float expected), height.found != 0);
        Assert.Equal(BitConverter.SingleToUInt32Bits(expected), BitConverter.SingleToUInt32Bits(height.height_metres));
    }
}
