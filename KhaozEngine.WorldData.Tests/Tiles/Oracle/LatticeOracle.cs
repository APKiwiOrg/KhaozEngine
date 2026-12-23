using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen corner ownership, plane lift and bilinear height over worlds decoded from the command payload.</summary>
internal static class LatticeOracle
{
    internal const uint First = 14100, CornerOperation = 7, HeightOperation = 8, Legacy = 0, Strict = 1;
    private const int Size = 64;

    internal readonly record struct Key(int Rx, int Rz);

    /// <summary>A negative shape length is an unallocated layer. A present one holds zeros that no height read touches.</summary>
    internal readonly record struct Layers(short[]? Heights, int ShapeLength);

    internal readonly record struct Region(Key Coord, Layers[] Planes);

    internal readonly record struct World(int PlaneCount, float PlaneHeight, float TileSize, Key[] Unloaded, Region[] Regions);

    internal static TileCommand[] Cases()
    {
        uint[][] candidates =
        [
            Document(1, 3f, 1f, Unloaded(),
                Block(0, 0, Heights(1, At(63, 63, 13))),
                Block(1, 0, Heights(100, At(0, 0, 104), At(63, 63, 163))),
                Block(0, 1, Heights(200, At(63, 0, 263))),
                Block(5, 5, Heights(300, At(63, 63, 363))),
                Block(6, 5, Heights(400, At(0, 63, 463)))),
        ];
        uint[][] blocked =
        [
            Document(1, 3f, 1f, Unloaded(Pair(1, 1), Pair(4, 1), Pair(10, 0), Pair(14, 0), Pair(19, 1)),
                Block(0, 1, Heights(200, At(63, 0, 263))),
                Block(5, 0, Heights(300, At(0, 63, 363))),
                Block(9, 0, Heights(400, At(63, 63, 463))),
                Block(20, 1, Heights(500, At(0, 0, 504)))),
        ];
        uint[][] seam = [Document(1, 3f, 1f, Unloaded(), Block(-1, -1, Heights(-100, At(0, 0, -150), At(63, 0, -137), At(63, 63, -125))))];
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        uint[][] limits =
        [
            Document(1, 3f, 1f, Unloaded(),
                Block(last, 0, Heights(500, At(63, 0, 563))),
                Block(0, last, Heights(600, At(0, 63, 663))),
                Block(last, last, Heights(700, At(63, 63, 763))),
                Block(least, 5, Heights(800, At(0, 0, 804), At(63, 0, 863)))),
        ];
        uint[][] zeros =
        [
            Document(3, 3f, 1f, Unloaded(),
                Block(0, 0, Unset(), Unset(), Heights(0, At(0, 0, 0))),
                Block(1, 0, Heights(150, At(0, 0, 154)), Unset(), Heights(25, At(0, 0, 29)))),
        ];
        uint[][] lifts = [Lifted(0.005f), Lifted(0.025f), Lifted(-0.025f), Lifted(200f), Lifted(-200f), Lifted(3e7f)];
        uint[][] prefix = [Document(2, 3f, 1f, Unloaded(), Block(0, 0, Prefix(), Unset()))];
        uint[] onePlane = Document(1, 3f, 1f, Unloaded(), Block(0, 0, Prefix()));
        uint[] twoPlanes = Document(2, 3f, 1f, Unloaded(), Block(0, 0, Prefix()));
        uint[] west = Block(-1, 0, Heights(500, At(63, 0, 563)));
        uint[] loaded = Document(1, 3f, 1f, Unloaded(), Block(0, 0, Unset()), west);
        uint[] unloaded = Document(1, 3f, 1f, Unloaded(Pair(0, 0)), west);
        uint[] low = Saddle(-42), raised = Saddle(187);
        uint[] planes = Join(Both(0, 0, 1), Both(640, 0, 1), Both(0, 0, -1));
        uint[] points = Join(Point(0.4f, -0.9f), Point(0.61f, -1.03f), Point(1.9f, -0.7f), Point(83f, -0.7f), Point(-0.0f, 0f), Point(-0.65f, 0.65f));

        return
        [
            Case(14100, CornerOperation, candidates, Candidates(Legacy)),
            Case(14101, CornerOperation, candidates, Candidates(Strict)),
            Case(14102, CornerOperation, blocked, Blocked(Legacy)),
            Case(14103, CornerOperation, blocked, Blocked(Strict)),
            Case(14104, CornerOperation, seam, Join(Both(-1, -1, 0), Both(-64, -64, 0), Both(0, -64, 0), Both(0, 0, 0), Both(-65, -64, 0))),
            Case(14105, CornerOperation, limits, Join(Both(int.MinValue, 0, 0), Both(0, int.MinValue, 0),
                Both(int.MinValue, int.MinValue, 0), Both(int.MinValue + 1, 0, 0), Both(int.MinValue, 320, 0),
                Both(int.MinValue + Size, 320, 0), Both(int.MaxValue, 0, 0))),
            Case(14106, CornerOperation, zeros, Join(Both(0, 0, 0), Both(0, 0, 1), Both(0, 0, 2), Both(64, 0, 0), Both(64, 0, 1),
                Both(64, 0, 2), Both(1000, 1000, 1))),
            Case(14107, CornerOperation, lifts, Join(Both(0, 0, 1), Both(1, 0, 1), Both(2, 0, 1), Both(2, 0, 2))),
            Case(14108, CornerOperation, prefix, Join(Both(0, 0, 0), Both(0, 0, 1))),
            Case(14109, CornerOperation, prefix, Join(Both(1, 0, 0), Both(1, 0, 1), Both(64, 0, 0))),
            Case(14110, CornerOperation, [onePlane], planes),
            Case(14111, CornerOperation, [onePlane, twoPlanes], planes),
            Case(14112, CornerOperation, [loaded], Both(0, 0, 0)),
            Case(14113, CornerOperation, [loaded, unloaded], Both(0, 0, 0)),
            Case(14114, HeightOperation, [low], points),
            Case(14115, HeightOperation, [low, raised], points),
        ];
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        uint operation = input.Word(0);
        if (operation != CornerOperation && operation != HeightOperation) throw new InvalidOperationException();
        int at = 1;
        World[] worlds = Worlds(input, ref at);
        int queries = at, end = input.Payload.Length / sizeof(uint);
        var rows = new List<TileRow>();
        for (int i = 0; i < worlds.Length; i++)
        {
            for (at = queries; at < end;)
            {
                TileRow[] result = operation == CornerOperation ? Corner(worlds[i], input, ref at) : Height(worlds[i], input, ref at);
                for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
            }
        }
        return rows.ToArray();
    }

    internal static World[] Worlds(in TileCommand input, ref int at)
    {
        var worlds = new World[Next(input, ref at)];
        for (int i = 0; i < worlds.Length; i++)
        {
            int planeCount = Next(input, ref at);
            float planeHeight = Real(input, ref at), tileSize = Real(input, ref at);
            var unloaded = new Key[Next(input, ref at)];
            for (int key = 0; key < unloaded.Length; key++) unloaded[key] = Coord(input, ref at);
            var regions = new Region[Next(input, ref at)];
            for (int region = 0; region < regions.Length; region++)
            {
                Key coord = Coord(input, ref at);
                var planes = new Layers[Next(input, ref at)];
                for (int plane = 0; plane < planes.Length; plane++) planes[plane] = Layer(input, ref at);
                regions[region] = new(coord, planes);
            }
            worlds[i] = new(planeCount, planeHeight, tileSize, unloaded, regions);
        }
        return worlds;
    }

    internal static int Next(in TileCommand input, ref int at) => (int)input.Word(sizeof(uint) * at++);

    internal static float Real(in TileCommand input, ref int at) => input.Float(sizeof(uint) * at++);

    internal static Key Coord(in TileCommand input, ref int at)
    {
        int rx = Next(input, ref at);
        return new(rx, Next(input, ref at));
    }

    private static Layers Layer(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        short[]? heights = null;
        if (length >= 0)
        {
            heights = new short[length];
            short fill = (short)Next(input, ref at);
            for (int i = 0; i < length; i++) heights[i] = fill;
            for (int edits = Next(input, ref at); edits > 0; edits--)
            {
                int index = Next(input, ref at);
                heights[index] = (short)Next(input, ref at);
            }
        }
        return new(heights, Next(input, ref at));
    }

    private static TileRow[] Corner(World world, in TileCommand input, ref int at)
    {
        bool strict = Next(input, ref at) == Strict;
        int x = Next(input, ref at), z = Next(input, ref at), plane = Next(input, ref at);
        try
        {
            return strict ? StrictRows(world, x, z, plane) : LegacyRows(world, x, z, plane);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Height(World world, in TileCommand input, ref int at)
    {
        float x = Real(input, ref at), z = Real(input, ref at);
        int plane = Next(input, ref at);
        try
        {
            return [TileRow.Float(1, HeightAt(world, x, z, plane))];
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] LegacyRows(World world, int x, int z, int plane)
    {
        short cm = CornerHeightCm(world, x, z, plane);
        bool resolved = TryResolveCorner(world, x, z, false, new Key[4], out _, out Region region, out int index, out _);
        return Sample(cm, true, resolved, region, plane, index);
    }

    private static TileRow[] StrictRows(World world, int x, int z, int plane)
    {
        RequirePlane(world, plane);
        var inspected = new Key[4];
        bool found = TryResolveCorner(world, x, z, true, inspected, out int count, out Region region, out int index, out Key missing);
        short cm = found ? ReadCorner(world, region, plane, index) : (short)0;
        TileRow[] sample = Sample(cm, found, found, region, plane, index);

        var rows = new TileRow[sample.Length + 2 * count + 4];
        for (int i = 0; i < sample.Length; i++) rows[i] = sample[i];
        int next = sample.Length;
        rows[next++] = new(8, TileFieldType.U8, found ? 2u : Contains(world.Unloaded, world.Unloaded.Length, missing) ? 1u : 0u);
        rows[next++] = new(9, TileFieldType.U8, (uint)count);
        for (int i = 0; i < count; i++)
        {
            rows[next++] = new(10, TileFieldType.I32, (uint)inspected[i].Rx);
            rows[next++] = new(11, TileFieldType.I32, (uint)inspected[i].Rz);
        }
        rows[next++] = new(12, TileFieldType.I32, (uint)missing.Rx, Present: !found);
        rows[next] = new(13, TileFieldType.I32, (uint)missing.Rz, Present: !found);
        return rows;
    }

    private static TileRow[] Sample(short cm, bool available, bool owned, Region region, int plane, int index)
    {
        short[]? authored = owned ? Plane(region, plane).Heights : null;
        short[]? source = authored is null && owned ? Plane(region, 0).Heights : authored;
        short sourceCm = source is null ? (short)0 : source[index];
        return
        [
            new(1, TileFieldType.I16, (ushort)cm, Present: available),
            new(2, TileFieldType.F32, Bits(cm * 0.01f), Present: available),
            new(3, TileFieldType.I32, (uint)region.Coord.Rx, Present: owned),
            new(4, TileFieldType.I32, (uint)region.Coord.Rz, Present: owned),
            new(5, TileFieldType.I32, authored is null ? 0u : (uint)plane, Present: owned),
            new(6, TileFieldType.I16, (ushort)sourceCm, Present: owned),
            new(7, TileFieldType.Bool, authored is null ? 0u : 1u, Present: owned),
        ];
    }

    private static int PlaneHeightCm(World world) => (int)MathF.Round(world.PlaneHeight * 100f);

    internal static short CornerHeightCm(World world, int x, int z, int plane)
    {
        RequirePlane(world, plane);
        if (TryResolveCorner(world, x, z, false, new Key[4], out _, out Region region, out int index, out _))
            return ReadCorner(world, region, plane, index);
        return LiftedCm(world, 0, plane);
    }

    private static float CornerHeight(World world, int x, int z, int plane) => CornerHeightCm(world, x, z, plane) * 0.01f;

    internal static float HeightAt(World world, float worldX, float worldZ, int plane)
    {
        float tx = worldX / world.TileSize, tz = -worldZ / world.TileSize;
        int x0 = (int)MathF.Floor(tx), z0 = (int)MathF.Floor(tz);
        float fx = tx - x0, fz = tz - z0;
        float h00 = CornerHeight(world, x0, z0, plane), h10 = CornerHeight(world, x0 + 1, z0, plane);
        float h01 = CornerHeight(world, x0, z0 + 1, plane), h11 = CornerHeight(world, x0 + 1, z0 + 1, plane);
        float south = h00 + (h10 - h00) * fx;
        float north = h01 + (h11 - h01) * fx;
        return south + (north - south) * fz;
    }

    private static short ReadCorner(World world, Region region, int plane, int index)
    {
        short[]? h = Plane(region, plane).Heights;
        if (h is not null) return h[index];
        short[]? ground = Plane(region, 0).Heights;
        return LiftedCm(world, ground is null ? 0 : ground[index], plane);
    }

    internal static short LiftedCm(World world, int baseCm, int plane) =>
        (short)Math.Clamp(baseCm + plane * PlaneHeightCm(world), short.MinValue, short.MaxValue);

    private static bool TryResolveCorner(World world, int x, int z, bool strict, Key[] inspectedRegions,
        out int inspectedCount, out Region region, out int index, out Key missingRegion)
    {
        int lx = FloorMod(x, Size), lz = FloorMod(z, Size);
        inspectedCount = 0;
        region = default;
        index = 0;
        missingRegion = Of(x, z);
        for (int candidate = 0; candidate < 4; candidate++)
        {
            bool west = (candidate & 1) != 0, south = (candidate & 2) != 0;
            if (strict && ((west && x == int.MinValue) || (south && z == int.MinValue))) continue;
            Key coord = Of(west ? x - 1 : x, south ? z - 1 : z);
            if (strict)
            {
                if (Contains(inspectedRegions, inspectedCount, coord)) continue;
                inspectedRegions[inspectedCount++] = coord;
            }
            for (int i = 0; i < world.Regions.Length; i++)
            {
                if (!Same(world.Regions[i].Coord, coord)) continue;
                region = world.Regions[i];
                index = (south ? Size - 1 : lz) * Size + (west ? Size - 1 : lx);
                return true;
            }
            if (strict && Contains(world.Unloaded, world.Unloaded.Length, coord))
            {
                missingRegion = coord;
                return false;
            }
        }
        return false;
    }

    internal static void RequirePlane(World world, int plane)
    {
        if ((uint)plane >= (uint)world.PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane));
    }

    private static Layers Plane(Region region, int p)
    {
        if ((uint)p >= (uint)region.Planes.Length) throw new ArgumentOutOfRangeException(nameof(p));
        return region.Planes[p];
    }

    private static bool Contains(Key[] keys, int count, Key key)
    {
        for (int i = 0; i < count; i++)
            if (Same(keys[i], key)) return true;
        return false;
    }

    internal static bool Same(Key left, Key right) => left.Rx == right.Rx && left.Rz == right.Rz;

    internal static Key Of(int worldX, int worldZ) => new(FloorDiv(worldX, Size), FloorDiv(worldZ, Size));

    private static int FloorDiv(int a, int b)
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

    private static uint[] Candidates(uint mode) => Join(Read(mode, 64, 0, 0), Read(mode, 64, 64, 0), Read(mode, 384, 384, 0),
        Read(mode, 128, 64, 0), Read(mode, 70, 130, 0), Read(mode, 320, 192, 0));

    private static uint[] Blocked(uint mode) => Join(Read(mode, 64, 64, 0), Read(mode, 320, 64, 0), Read(mode, 640, 64, 0),
        Read(mode, 960, 64, 0), Read(mode, 1280, 64, 0));

    private static uint[] Lifted(float planeHeight) => Document(3, planeHeight, 1f, Unloaded(),
        Block(0, 0, Heights(7, At(0, 0, short.MaxValue), At(1, 0, short.MinValue)), Unset(), Unset()));

    private static uint[] Saddle(int northEast) => Document(1, 3f, 1.3f, Unloaded(),
        Block(0, 0, Heights(0, At(0, 0, 13), At(1, 0, 157), At(0, 1, 211), At(1, 1, northEast), At(63, 0, 90))));

    private static uint[] Document(int planeCount, float planeHeight, float tileSize, uint[] unloaded, params uint[][] regions) =>
        Join([Word(planeCount), Bits(planeHeight), Bits(tileSize)], unloaded, [Word(regions.Length)], Join(regions));

    private static uint[] Unloaded() => [Word(0)];

    private static uint[] Unloaded(params uint[][] keys) => Join([Word(keys.Length)], Join(keys));

    private static uint[] Block(int rx, int rz, params uint[][] planes) => Join(Pair(rx, rz), [Word(planes.Length)], Join(planes));

    private static uint[] Heights(int fill, params uint[][] edits) =>
        Join([Word(Size * Size), Word(fill), Word(edits.Length)], Join(edits), [Word(-1)]);

    private static uint[] Prefix() => [Word(1), Word(1), Word(0), Word(0)];

    private static uint[] Unset() => Pair(-1, -1);

    internal static uint[] At(int x, int z, int cm) => Pair(z * Size + x, cm);

    private static uint[] Both(int x, int z, int plane) => Join(Read(Legacy, x, z, plane), Read(Strict, x, z, plane));

    private static uint[] Read(uint mode, int x, int z, int plane) => [mode, Word(x), Word(z), Word(plane)];

    private static uint[] Point(float x, float z) => [Bits(x), Bits(z), Word(0)];

    private static uint[] Pair(int first, int second) => [Word(first), Word(second)];

    internal static uint Word(int value) => (uint)value;

    internal static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    internal static uint[] Join(params uint[][] parts)
    {
        int length = 0;
        for (int i = 0; i < parts.Length; i++) length += parts[i].Length;
        var words = new uint[length];
        int next = 0;
        for (int i = 0; i < parts.Length; i++)
            for (int word = 0; word < parts[i].Length; word++) words[next++] = parts[i][word];
        return words;
    }

    private static TileCommand Case(uint step, uint operation, uint[][] worlds, uint[] queries) =>
        TileOracleInput.Coordinates(step, Payload(operation, worlds, queries));

    internal static byte[] Payload(uint operation, uint[][] worlds, uint[] queries)
    {
        uint[] words = Join([operation, Word(worlds.Length)], Join(worlds), queries);
        byte[] payload = new byte[words.Length * sizeof(uint)];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(words[i / sizeof(uint)] >> (8 * (i % sizeof(uint))));
        return payload;
    }
}
