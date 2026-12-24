using System;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class CoordinatesOracle
{
    internal const uint RegionOf = 1, RegionRect = 2, Truncate = 3, TileSpace = 4, SquareSum = 5, Area = 6;
    private const int Size = 64;

    internal static TileCommand[] Cases() =>
    [
        Case(14001, RegionOf, [Word(-65), Word(64)]),
        Case(14002, RegionOf, [Word(-64), Word(63)]),
        Case(14003, RegionOf, [Word(-1), Word(0)]),
        Case(14004, RegionOf, [Word(0), Word(-1)]),
        Case(14005, RegionOf, [Word(63), Word(-64)]),
        Case(14006, RegionOf, [Word(64), Word(-65)]),
        Case(14007, RegionOf, [Word(int.MinValue), Word(int.MaxValue)]),
        Case(14008, RegionRect,
        [
            Word(int.MaxValue), Word(int.MinValue), Word(1), Word(-1), Word(1),
            Word(33554430), Word(-33554433), Word(1), Word(1), Word(0),
            Word(33554431), Word(33554430), Word(1), Word(1), Word(0),
            Word(33554429), Word(-33554432), Word(1), Word(1), Word(63),
            Word(33554429), Word(-33554432), Word(1), Word(1), Word(64),
            Word(-33554433), Word(0), Word(1), Word(0), Word(1),
            Word(0), Word(0), Word(-1), Word(0), Word(-40),
            Word(0), Word(0), Word(0), Word(0), Word(1073741824),
        ]),
        Case(14009, Truncate,
        [
            Word(0x7fc00000), Word(0x7fa00001), Bits(float.PositiveInfinity), Bits(float.NegativeInfinity),
            Bits(float.MaxValue), Bits(float.MinValue), Bits(2147483520f), Bits(2147483648f),
            Bits(-2147483648f), Bits(-2147483904f), Bits(-0.0f), Bits(0.99999994f),
            Bits(-0.99999994f), Bits(-float.Epsilon), Bits(64.5f), Bits(-65.5f),
        ]),
        Case(14010, TileSpace,
        [
            Bits(0f), Bits(0f), Bits(2.5f),
            Bits(-0.0f), Bits(-0.0f), Bits(2.5f),
            Bits(0.1f), Bits(-0.7f), Bits(0.3f),
            Bits(-65.5f), Bits(64.5f), Bits(1.3f),
            Bits(3e38f), Bits(-3e38f), Bits(10f),
        ]),
        Case(14011, SquareSum,
        [
            Word(3), Word(4), Word(0), Word(0),
            Word(-5), Word(0), Word(0), Word(0),
            Word(10), Word(20), Word(10), Word(15),
        ]),
        Case(14012, SquareSum,
        [
            Word(int.MinValue), Word(0), Word(int.MaxValue), Word(0),
            Word(int.MinValue), Word(0), Word(int.MaxValue), Word(92682),
            Word(int.MinValue), Word(0), Word(int.MaxValue), Word(92681),
            Word(int.MinValue), Word(int.MinValue), Word(int.MaxValue), Word(int.MaxValue),
            Word(int.MaxValue), Word(int.MinValue), Word(int.MinValue), Word(int.MaxValue),
        ]),
        Case(14013, Area, [Word(int.MinValue), Word(int.MinValue), Word(int.MaxValue - 1), Word(int.MaxValue)]),
        Case(14014, Area, [Word(int.MinValue), Word(int.MinValue), Word(int.MaxValue), Word(int.MaxValue)]),
    ];

    internal static TileRow[] Evaluate(in TileCommand input) => input.Word(0) switch
    {
        RegionOf => Regions(input),
        RegionRect => Rectangles(input),
        Truncate => Truncations(input),
        TileSpace => Conversions(input),
        SquareSum => Distances(input),
        Area => Areas(input),
        _ => throw new InvalidOperationException(),
    };

    private static TileRow[] Regions(in TileCommand input)
    {
        int x = Operand(input, 0), z = Operand(input, 1);
        return
        [
            Signed(1, FloorDiv(x, Size)), Signed(2, FloorDiv(z, Size)),
            Signed(3, FloorMod(x, Size)), Signed(4, FloorMod(z, Size)),
        ];
    }

    private static TileRow[] Rectangles(in TileCommand input)
    {
        const int operands = 5, fields = 10;
        var rows = new TileRow[Count(input) / operands * fields];
        for (int from = 0, to = 0; to < rows.Length; from += operands, to += fields)
        {
            int rx = Operand(input, from) + Operand(input, from + 2), rz = Operand(input, from + 1) + Operand(input, from + 3);
            int originX = rx * Size, originZ = rz * Size, n = Operand(input, from + 4);
            long x = (long)originX - n, z = (long)originZ - n, width = Size + 2L * n, height = Size + 2L * n;
            bool created = Fits(x) && Fits(z) && Fits(width) && Fits(height) && Fits(x + width) && Fits(z + height);
            rows[to] = Signed(1, rx);
            rows[to + 1] = Signed(2, rz);
            rows[to + 2] = Signed(3, originX);
            rows[to + 3] = Signed(4, originZ);
            rows[to + 4] = Checked(5, (long)originX + Size, Fits((long)originX + Size));
            rows[to + 5] = Checked(6, (long)originZ + Size, Fits((long)originZ + Size));
            rows[to + 6] = Checked(7, x, created);
            rows[to + 7] = Checked(8, z, created);
            rows[to + 8] = Checked(9, width, created);
            rows[to + 9] = Checked(10, height, created);
        }
        return rows;
    }

    private static TileRow[] Truncations(in TileCommand input)
    {
        var rows = new TileRow[Count(input)];
        for (int i = 0; i < rows.Length; i++) rows[i] = Signed(1, (int)Single(input, i));
        return rows;
    }

    private static TileRow[] Conversions(in TileCommand input)
    {
        const int operands = 3, fields = 6;
        var rows = new TileRow[Count(input) / operands * fields];
        for (int from = 0, to = 0; to < rows.Length; from += operands, to += fields)
        {
            float tileX = Single(input, from), tileZ = Single(input, from + 1), tileSize = Single(input, from + 2);
            float worldX = tileX * tileSize, worldZ = -tileZ * tileSize;
            double wideX = worldX, wideZ = worldZ;
            rows[to] = TileRow.Float(1, worldX);
            rows[to + 1] = TileRow.Float(2, worldZ);
            rows[to + 2] = TileRow.Float(3, worldX / tileSize);
            rows[to + 3] = TileRow.Float(4, -worldZ / tileSize);
            rows[to + 4] = TileRow.Double(5, wideX / tileSize);
            rows[to + 5] = TileRow.Double(6, -wideZ / tileSize);
        }
        return rows;
    }

    private static TileRow[] Distances(in TileCommand input)
    {
        const int operands = 4, fields = 3;
        var rows = new TileRow[Count(input) / operands * fields];
        UInt128 last = 0ul;
        for (int from = 0, to = 0; to < rows.Length; from += operands, to += fields)
        {
            long ex = (long)Operand(input, from) - Operand(input, from + 2);
            long ez = (long)Operand(input, from + 1) - Operand(input, from + 3);
            ulong ax = (ulong)Math.Abs(ex), az = (ulong)Math.Abs(ez);
            UInt128 sq = (UInt128)ax * ax + (UInt128)az * az;
            rows[to] = new(1, TileFieldType.U64, (ulong)sq);
            rows[to + 1] = new(2, TileFieldType.U8, (ulong)(sq >> 64));
            rows[to + 2] = new(3, TileFieldType.I32, sq == last ? 0u : sq < last ? uint.MaxValue : 1u, Present: from != 0);
            last = sq;
        }
        return rows;
    }

    private static TileRow[] Areas(in TileCommand input)
    {
        int x0 = Operand(input, 0), z0 = Operand(input, 1), x1 = Operand(input, 2), z1 = Operand(input, 3);
        Int128 total = (Int128)((long)x1 - x0 + 1) * ((long)z1 - z0 + 1);
        return [new(1, TileFieldType.U64, (ulong)total), new(2, TileFieldType.U8, (ulong)(total >> 64))];
    }

    internal static int FloorDiv(int a, int b)
    {
        int q = a / b;
        if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
        return q;
    }

    internal static int FloorMod(int a, int b)
    {
        int m = a % b;
        return m < 0 ? m + b : m;
    }

    private static bool Fits(long value) => !(value < int.MinValue || value > int.MaxValue);

    private static TileRow Signed(uint id, int value) => new(id, TileFieldType.I32, (uint)value);

    private static TileRow Checked(uint id, long value, bool present) =>
        new(id, TileFieldType.I32, (uint)value, Present: present);

    private static int Count(in TileCommand input) => input.Payload.Length / sizeof(uint) - 1;

    private static int Operand(in TileCommand input, int index) => (int)input.Word((index + 1) * sizeof(uint));

    private static float Single(in TileCommand input, int index) => input.Float((index + 1) * sizeof(uint));

    private static uint Word(int value) => (uint)value;

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static TileCommand Case(uint step, uint operation, uint[] operands)
    {
        byte[] payload = new byte[(operands.Length + 1) * sizeof(uint)];
        for (int i = 0; i < payload.Length; i++)
        {
            uint word = i < sizeof(uint) ? operation : operands[i / sizeof(uint) - 1];
            payload[i] = (byte)(word >> (8 * (i % sizeof(uint))));
        }
        return TileOracleInput.Coordinates(step, payload);
    }
}
