using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native lowest corner with the live scan, and replays the steps of both and of the loaded corners.</summary>
public sealed unsafe class TileLowestParityTests
{
    private const int Size = TileRegion.Size;
    // The corners of one region with the seams that it supplies when no neighbour is loaded.
    private const long Supplied = (Size + 1) * (Size + 1);

    internal readonly record struct CornerRange(int Plane, int X0, int X1, int Z0, int Z1);

    private static CornerRange Everywhere(int plane) => new(plane, int.MinValue, int.MaxValue, int.MinValue, int.MaxValue);

    [NativeFact]
    public void FullDomainIncludesTheUnsuppliedBase()
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        using var mirror = document.StartNativeMirror();
        Raise(document, default, 500);

        using var read = Read(document, null);
        Assert.Equal((0, Supplied), Lowest(read, document, Everywhere(0)));
        Assert.Equal((300, Supplied), Lowest(read, document, Everywhere(1)));
        Assert.Equal((800, Supplied), Lowest(read, document, new(1, 0, Size, 0, Size)));
        Assert.Equal((300, Supplied), Lowest(read, document, new(1, 0, Size, 0, Size + 1)));

        Raise(document, new(1, 1), 600);
        using var grown = Read(document, null);
        Assert.Equal((300, 2 * Supplied - 1), Lowest(grown, document, Everywhere(1)));
        Assert.Equal((300, Supplied), Lowest(read, null, Everywhere(1)));
    }

    [NativeFact]
    public void RangesFollowTheLiveScanAcrossSeamsAndLimits()
    {
        const int worlds = 24, ranges = 64, last = int.MaxValue / Size, first = int.MinValue / Size;
        var random = new Random(54);
        var seen = new HashSet<(bool Limits, bool Base, bool Failed)>();
        for (int world = 0; world < worlds; world++)
        {
            bool limits = world % 2 != 0;
            var document = new TileWorldDocument { PlaneCount = 2 };
            using var mirror = document.StartNativeMirror();
            for (int left = random.Next(1, 7); left > 0; left--) Load(new(Region(), Region()));
            // The origin of this one wraps onto that of another region.
            document.GetOrCreateRegion(limits ? new(last + 1, last) : new(1 << 26, 0)).Planes[0].Heights = [-900];
            // A region that loads into a freed slot comes before the ones that were there first.
            var gone = document.Regions.Keys.First();
            Assert.True(document.DetachRegion(gone));
            Load(gone);
            Assert.Equal(gone, document.Regions.Keys.First());

            using var read = Read(document, null);
            for (int i = 0; i < ranges; i++)
            {
                int x = Corner(), z = Corner(), plane = random.Next(3) == 0 ? 1 : 0;
                var (lowest, _) = Lowest(read, document, new(plane, x, Past(x), z, Past(z)), out var outcome);
                bool failed = outcome.kind != 0;
                seen.Add((limits, !failed && lowest == plane * document.PlaneHeightCm, failed));
            }

            void Load(RegionCoord key)
            {
                // Only a range that reaches past the end of a short layer fails.
                var heights = new short[random.Next(8) == 0 ? random.Next(TileRegion.TileCount) : TileRegion.TileCount];
                for (int i = 0; i < heights.Length; i++) heights[i] = (short)(random.Next(900) + 50);
                document.GetOrCreateRegion(key).Planes[0].Heights = heights;
            }

            int Region() => limits ? random.Next(2) == 0 ? last : first : random.Next(-1, 2);
            int Corner() => unchecked((limits ? int.MaxValue - Size : -Size) + random.Next(3 * Size));
            int Past(int corner) => random.Next(16) == 0 ? int.MaxValue
                : (int)Math.Clamp(corner + (long)random.Next(-1, random.Next(2) == 0 ? 4 : 2 * Size), int.MinValue, int.MaxValue);
        }
        Assert.Equal(6, seen.Count);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        Assert.Equal(LowestOracle.LowestOperation, command.Word(0));
        int queries = 1;
        var worlds = CellsOracle.Worlds(command, ref queries);
        var bounds = new Dictionary<ulong, TileLoadedCorners>();
        return TileWorldReplay.Run(command, worlds, Apply, Answer);

        // The first failure depends on the region order, and a table emptied from its end fills up again in the order given.
        static void Apply(TileWorldDocument document, CellsOracle.Cells world)
        {
            foreach (var key in document.Regions.Keys.Reverse().ToArray()) Assert.True(document.DetachRegion(key));
            TileCellsParityTests.Apply(document, world);
            Assert.Equal(world.Heights.Regions.Select(region => new RegionCoord(region.Coord.Rx, region.Coord.Rz)), document.Regions.Keys);
        }

        // The loaded corners have no C export, so a held read repeats those of the document that it was published from.
        List<TileRow> Answer(in TileNativeRead read, TileWorldDocument? live)
        {
            if (live is not null) bounds.Add(read.Generation, TileLoadedCorners.Of(live));
            var rows = new List<TileRow>();
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                var query = LowestOracle.ReadQuery(command, ref at);
                var (x0, x1, z0, z1) = query.Range;
                if (query.Under)
                    bounds[read.Generation].Under(query.Metres.MinX, query.Metres.MaxX, query.Metres.MinZ, query.Metres.MaxZ,
                        out x0, out x1, out z0, out z1);
                var (lowest, corners) = Lowest(read, live, new(query.Plane, x0, x1, z0, z1), out var outcome);
                rows.AddRange(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) :
                [
                    Edge(1, x0), Edge(2, x1), Edge(3, z0), Edge(4, z1),
                    new(5, TileFieldType.I16, (ushort)lowest), new(6, TileFieldType.I64, (ulong)corners),
                ]);

                TileRow Edge(uint id, int value) => new(id, TileFieldType.I32, (uint)value, Present: query.Under);
            }
            return rows;
        }
    }

    internal static (int Lowest, long Read) Lowest(in TileNativeRead read, TileWorldDocument? live, CornerRange range)
    {
        var answer = Lowest(read, live, range, out var outcome);
        Assert.Equal(0, outcome.kind);
        return answer;
    }

    /// <summary>The native answer, compared with the live scan unless there is no document.</summary>
    private static (int Lowest, long Read) Lowest(in TileNativeRead read, TileWorldDocument? live, CornerRange range,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = new khaoz_tiles_corner_range
        {
            byte_size = (uint)sizeof(khaoz_tiles_corner_range), abi_version = KHAOZ_NATIVE_ABI_VERSION, plane = range.Plane,
            x0 = range.X0, x1 = range.X1, z0 = range.Z0, z1 = range.Z1,
        };
        short lowest;
        long corners;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_lowest_corner(lease, &context, &request, &lowest, &corners, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        (int Lowest, long Read) answer = (lowest, corners);
        if (live is not null) TileCellsParityTests.AssertLive(() => Assert.Equal(LiveScan(live, range), answer), failure);
        return answer;
    }

    private static (int Lowest, long Read) LiveScan(TileWorldDocument live, CornerRange range)
    {
        int lowest = TileCollisionBoxes.LowestCornerCm(live, range.Plane, range.X0, range.X1, range.Z0, range.Z1, out long read);
        return (lowest, read);
    }

    private static void Raise(TileWorldDocument document, RegionCoord key, short cm) =>
        Array.Fill(document.GetOrCreateRegion(key).Planes[0].Heights = new short[TileRegion.TileCount], cm);
}
