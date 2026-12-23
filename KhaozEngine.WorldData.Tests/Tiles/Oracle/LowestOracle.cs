using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen lowest corner of a range, and the range under world extents inside the loaded regions.</summary>
internal static class LowestOracle
{
    internal const uint LowestOperation = 1;
    internal const int RangeQuery = 0, ExtentsQuery = 1;
    private const int Size = 64, Least = int.MinValue, Most = int.MaxValue, First = Least / Size, Last = Most / Size;

    internal readonly record struct Corners(int X0, int X1, int Z0, int Z1);

    internal readonly record struct Extents(double MinX, double MaxX, double MinZ, double MaxZ);

    /// <summary>A range as it stands, or the extents that it comes from.</summary>
    internal readonly record struct Query(bool Under, int Plane, Corners Range, Extents Metres);

    internal static TileCommand[] Cases()
    {
        uint[] southwest = Raised(0, 0, 500), southeast = Raised(1, 0, 520), northwest = Raised(0, 1, 540), northeast = Raised(1, 1, 560);
        uint[] open = Document(2, 1f, southwest, southeast, northwest), closed = Document(2, 1f, southwest, southeast, northwest, northeast);
        uint[] rectangles = Join(Ask(0, 60, 65, 60, 65), Ask(1, 60, 65, 60, 65), Ask(0, 65, 65, 65, 65), Ask(0, 60, 64, 60, 64));
        return
        [
            Inverted(20001), Empty(20002), Islands(20003), Seams(20004), Limits(20005), UnderExtents(20006),
            Case(20007, [open], rectangles), Case(20008, [open, closed], rectangles),
        ];
    }

    private static TileCommand Inverted(uint step) => Case(step, [Document(1, 1f, Level(0, 0, 120))], Join(
        Ask(0, 5, 4, 0, 9), Ask(0, 0, 9, 5, 4), Ask(0, 9, 2, 0, 9), Ask(0, 0, 9, 9, 2), Ask(0, Most, Least, Most, Least),
        Ask(1, 5, 4, 0, 9), Ask(-1, 0, 9, 5, 4),
        Ask(0, 5, 5, 4, 4), Ask(1, 5, 5, 4, 4), Ask(1, 900, 900, 900, 900)));

    // Two planes three metres apart, 1 metre tiles and no region.
    private static TileCommand Empty(uint step) => Case(step, [[Word(2), Bits(3f), Bits(1f), 0]], Join(
        Everywhere(0), Everywhere(1), Everywhere(2), Ask(1, 7, 7, -9, -9), Under(1, -1e30, 1e30, -1e30, 1e30), Ask(2, 1, 0, 0, 0)));

    private static TileCommand Islands(uint step)
    {
        uint[] world = Document(2, 1f, Block(1000, -2000, Bare(Filled(700, At(10, 10, 90))), Bare(Filled(450))), Raised(-3, 2, 500));
        return Case(step, [world], Join(
            Everywhere(0), Everywhere(1), Ask(0, 64000, 64063, -128000, -127937), Ask(0, 64000, 64064, -128000, -127936),
            Ask(0, 64000, 64065, -128000, -127936), Ask(0, 64005, 64006, -127999, -127997), Ask(1, -192, -128, 128, 192),
            Ask(0, -100, 60000, -100000, 0), Ask(1, -100, 60000, -100000, 0), Ask(0, -130, 70000, 150, 150)));
    }

    private static TileCommand Seams(uint step)
    {
        const int beside = 5, alias = 1 << 26;
        uint[] southwest = Raised(0, 0, 300, At(63, 63, 210)), southeast = Raised(1, 0, 400, At(0, 63, 220));
        uint[] northwest = Raised(0, 1, 500, At(63, 0, 230)), low = Block(beside, beside, Bare(Filled(600)));
        uint[] cut = Block(0, 1, Bare(Filled(500, At(63, 0, 230))), Bare(Layer(63, 350)));
        return Case(step,
        [
            Document(2, 1f, southeast, southwest, northwest), Document(2, 1f, southeast, southwest), Document(2, 1f, southwest),
            Document(2, 1f, southeast, low, cut), Document(2, 1f, Raised(alias, 1, 100), low, cut),
        ], Join(
            Ask(0, 64, 64, 64, 64), Ask(0, 64, 65, 64, 65), Ask(0, 63, 65, 63, 65), Ask(0, 0, 64, 0, 64), Everywhere(1),
            Ask(1, 320, 320, 320, 320), Ask(1, 0, 3, 64, 64), Ask(1, 63, 64, 64, 64)));
    }

    private static TileCommand Limits(uint step)
    {
        const int past = Last + 1, alias = 1 << 26;
        uint[] ends = Document(1, 1f, Level(Last, 0, 500, At(63, 0, 430)), Level(0, Last, 600, At(0, 63, 440)),
            Level(Last, Last, 700, At(63, 63, 450)), Level(First, 5, 800));
        uint[] wrapped = Document(1, 1f, Level(past, 0, -900), Level(0, alias, -800), Level(0, 0, 120));
        return Case(step, [ends, wrapped], Join(
            Everywhere(0), Ask(0, Least, Least, 0, 63), Ask(0, 0, 63, Least, Least), Ask(0, Least, Least, Least, Least),
            Ask(0, Least, Least, 0, 64), Ask(0, Most, Most, Most, Most), Ask(0, Least, Least + 64, 320, 384),
            Ask(0, Least, Least + 3, 0, 3), Ask(0, 0, 3, 0, 3)));
    }

    private static TileCommand UnderExtents(uint step)
    {
        const float wide = 1.3f;
        const int alias = 1 << 26;
        // The next double past the metres of corner 64, which a float quotient rounds back onto it.
        const double seam = 64 * (double)wide, past = seam + 1.0 / (1L << 46), all = 1e30, far = 1e12;
        uint[] near = Document(1, wide, Level(-1, 0, 150), Level(1, 2, 130, At(5, 5, -70)));
        uint[] ends = Document(1, 0.5f, Level(First, 0, 160), Level(Last, -3, 170));
        uint[] wrapped = Document(1, 1f, Level(alias, 0, 100), Level(0, 0, 120));
        return Case(step, [near, ends, wrapped], Join(
            Under(0, -10, 20, -50, -3), Under(0, seam, seam, -seam, -seam), Under(0, past, past, -past, -past),
            Under(0, -all, all, -all, all),
            Under(0, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity),
            Under(0, double.NaN, double.NaN, double.NaN, double.NaN), Under(0, 20, -10, -3, -50), Under(1, 20, -10, -3, -50),
            Under(0, far, 2 * far, -2 * far, -far), Under(0, -0.0, 0.0, -0.0, 0.0)));
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        if (input.Word(0) != LowestOperation) throw new InvalidOperationException();
        int at = 1;
        Cells[] worlds = CellsOracle.Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
            for (at = queries; at < end;)
            {
                TileRow[] result = Answer(worlds[i].Heights, ReadQuery(input, ref at));
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        return rows.ToArray();
    }

    internal static Query ReadQuery(in TileCommand input, ref int at)
    {
        bool under = Next(input, ref at) == ExtentsQuery;
        int plane = Next(input, ref at);
        return under
            ? new(true, plane, default, new(Wide(input, ref at), Wide(input, ref at), Wide(input, ref at), Wide(input, ref at)))
            : new(false, plane, new(Next(input, ref at), Next(input, ref at), Next(input, ref at), Next(input, ref at)), default);
    }

    private static double Wide(in TileCommand input, ref int at)
    {
        ulong low = (uint)Next(input, ref at);
        return BitConverter.UInt64BitsToDouble(low | (ulong)(uint)Next(input, ref at) << 32);
    }

    private static TileRow[] Answer(World world, Query query)
    {
        try
        {
            Corners range = query.Under ? CornersUnder(world, query.Metres) : query.Range;
            short lowest = LowestCornerCm(world, query.Plane, range.X0, range.X1, range.Z0, range.Z1, out long read);
            return
            [
                Edge(1, range.X0, query.Under), Edge(2, range.X1, query.Under), Edge(3, range.Z0, query.Under), Edge(4, range.Z1, query.Under),
                new(5, TileFieldType.I16, (ushort)lowest), new(6, TileFieldType.I64, (ulong)read),
            ];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }

        static TileRow Edge(uint id, int value, bool under) => new(id, TileFieldType.I32, (uint)value, Present: under);
    }

    internal static Corners CornersUnder(World document, Extents metres)
    {
        long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
        for (int i = 0; i < document.Regions.Length; i++)
        {
            Key region = document.Regions[i].Coord;
            minX = Math.Min(minX, region.Rx);
            maxX = Math.Max(maxX, region.Rx);
            minZ = Math.Min(minZ, region.Rz);
            maxZ = Math.Max(maxZ, region.Rz);
        }
        Corners loaded = minX > maxX
            ? new(0, 0, 0, 0)
            : new(Corner(minX * Size), Corner((maxX + 1) * Size), Corner(minZ * Size), Corner((maxZ + 1) * Size));
        return new(
            Clamp(Math.Floor(metres.MinX / document.TileSize), loaded.X0, loaded.X1),
            Clamp(Math.Ceiling(metres.MaxX / document.TileSize), loaded.X0, loaded.X1),
            Clamp(Math.Floor(-metres.MaxZ / document.TileSize), loaded.Z0, loaded.Z1),
            Clamp(Math.Ceiling(-metres.MinZ / document.TileSize), loaded.Z0, loaded.Z1));
    }

    private static int Corner(long corner) => (int)Math.Clamp(corner, int.MinValue, int.MaxValue);

    private static int Clamp(double corner, int min, int max) => !(corner > min) ? min : !(corner < max) ? max : (int)corner;

    internal static short LowestCornerCm(World document, int plane, int x0, int x1, int z0, int z1, out long cornersRead)
    {
        cornersRead = 0;
        if (x0 > x1 || z0 > z1) return short.MaxValue;
        short lowest = short.MaxValue;
        long owned = 0, read = 0;
        HashSet<(int X, int Z)>? seams = null;
        for (int i = 0; i < document.Regions.Length; i++)
        {
            Key region = document.Regions[i].Coord;
            int originX = region.Rx * Size, originZ = region.Rz * Size;
            if (!Same(Of(originX, originZ), region)) continue;
            long ox = originX, oz = originZ;
            long ax = Math.Max(x0, ox), bx = Math.Min(x1, ox + Size - 1);
            long az = Math.Max(z0, oz), bz = Math.Min(z1, oz + Size - 1);
            if (ax <= bx && az <= bz)
            {
                for (long z = az; z <= bz; z++)
                    for (long x = ax; x <= bx; x++)
                        lowest = Math.Min(lowest, CornerHeightCm(document, (int)x, (int)z, plane));
                long count = (bx - ax + 1) * (bz - az + 1);
                owned += count;
                read += count;
            }
            int east = unchecked((int)(ox + Size)), north = unchecked((int)(oz + Size));
            bool eastInRange = east >= x0 && east <= x1, northInRange = north >= z0 && north <= z1;
            if (eastInRange)
                for (long z = az; z <= bz; z++)
                    ReadSeamCorner(document, plane, east, (int)z, ref seams, ref lowest, ref read);
            if (northInRange)
                for (long x = ax; x <= bx; x++)
                    ReadSeamCorner(document, plane, (int)x, north, ref seams, ref lowest, ref read);
            if (eastInRange && northInRange) ReadSeamCorner(document, plane, east, north, ref seams, ref lowest, ref read);
        }
        Int128 total = (Int128)((long)x1 - x0 + 1) * ((long)z1 - z0 + 1);
        if (total > owned + (seams?.Count ?? 0)) lowest = Math.Min(lowest, UnsuppliedCornerHeightCm(document, plane));
        cornersRead = read;
        return lowest;
    }

    private static void ReadSeamCorner(World document, int plane, int x, int z, ref HashSet<(int X, int Z)>? seams, ref short lowest,
        ref long read)
    {
        if (IsLoaded(document, Of(x, z))) return;
        seams ??= new HashSet<(int X, int Z)>();
        if (!seams.Add((x, z))) return;
        lowest = Math.Min(lowest, CornerHeightCm(document, x, z, plane));
        read++;
    }

    private static bool IsLoaded(World document, Key key)
    {
        for (int i = 0; i < document.Regions.Length; i++)
            if (Same(document.Regions[i].Coord, key)) return true;
        return false;
    }

    private static short UnsuppliedCornerHeightCm(World document, int plane)
    {
        RequirePlane(document, plane);
        return LiftedCm(document, 0, plane);
    }

    private static uint[] Level(int rx, int rz, int cm) => Block(rx, rz, Bare(Filled(cm)));

    private static uint[] Level(int rx, int rz, int cm, uint[] edit) => Block(rx, rz, Bare(Filled(cm, edit)));

    /// <summary>A second plane that the first one lifts.</summary>
    private static uint[] Raised(int rx, int rz, int cm) => Block(rx, rz, Bare(Filled(cm)), Bare(Unset()));

    private static uint[] Raised(int rx, int rz, int cm, uint[] edit) => Block(rx, rz, Bare(Filled(cm, edit)), Bare(Unset()));

    private static uint[] Everywhere(int plane) => Ask(plane, Least, Most, Least, Most);

    private static uint[] Ask(int plane, int x0, int x1, int z0, int z1) =>
        [RangeQuery, Word(plane), Word(x0), Word(x1), Word(z0), Word(z1)];

    private static uint[] Under(int plane, double minX, double maxX, double minZ, double maxZ) =>
        Join([ExtentsQuery, Word(plane)], Halves(minX), Halves(maxX), Halves(minZ), Halves(maxZ));

    private static uint[] Halves(double value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        return [(uint)bits, (uint)(bits >> 32)];
    }

    private static TileCommand Case(uint step, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Boxes(step, Payload(LowestOperation, worlds, queries));
}
