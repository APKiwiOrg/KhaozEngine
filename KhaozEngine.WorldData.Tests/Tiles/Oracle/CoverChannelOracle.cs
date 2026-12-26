using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverBatchOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;
using Ground = KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverSampleOracle.Ground;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen foliage batches, lattices and matrices. A batch follows the direct build, and a world says whether the captured one differs there.</summary>
internal static class CoverChannelOracle
{
    internal const uint First = 24021, BuildCover = 2, LayLattice = 3, TransformCover = 4;
    internal const int MatrixSide = 4;
    private const int Size = RegionSide;
    private const uint Addresses = 0, Empty = 1, Refused = 2;

    /// <summary>The rest of a layer, with one model key for each weight.</summary>
    internal readonly record struct Sowing(Planting Planting, string[] Keys);

    internal readonly record struct Field(Scene Scene, Sowing[] Sowings, bool CapturedDiffers);

    /// <summary>The quality is what a reader compares each rank with.</summary>
    internal readonly record struct Request(Key Region, bool Smooth, float Quality);

    internal readonly record struct Span(Key Region, float TileSize, float Spacing);

    /// <summary>A row with the matrix that .NET 10 made of it on macOS with ARM64.</summary>
    internal readonly record struct Turned(Plant Plant, float[] Matrix);

    /// <summary>What the edge steps change from world to world.</summary>
    private readonly record struct Edge(Key Region, Key Next, float TileSize, Layer Layer, Planting Planting, int X, int Z, int BeyondX, int BeyondZ);

    internal static TileCommand[] Cases() =>
    [
        Alternating(24021), WithoutLayers(24022), NorthEdge(24023), WestEdge(24024), BroadTiles(24025), Ends(24026), CandidateLimit(24027),
        Vanishing(24028), Matrices(24029),
    ];

    /// <summary>Layers on planes 1, 0, 1, 2 and 1 over one bumpy patch, with other objects on each plane. The third is empty and the fourth has no ground.</summary>
    private static TileCommand Alternating(uint step)
    {
        const int west = 8, south = 24;
        uint[] ground = Earth(Bumpy(west, south));
        Layer patch = Everywhere() with { OriginX = west, OriginZ = -40f, CellSize = 8f, Width = 3, Height = 3, DoorClearance = 2f, EdgeFade = 0.5f };
        byte[] thin = Solid(9);
        thin[0] = 0;
        thin[4] = 128;
        thin[8] = 60;
        uint[] world = CoverOracle.World(Document(3, 1f, Block(0, 0, ground, ground, Bare(Unset()))),
            [new('s', 7, 5, 1, false, null), new('r', 5, 7, 0, true, null), new('d', 1, 1, 0, false, ["door"])],
            [[Put('s', 9, 25), Put('s', 16, 25, 0, 1), Put('r', 9, 32, 0, 2), Put('r', 17, 32, 0, 1), Put('d', 20, 31, 0, 1), Put('d', 12, 31)]],
            patch with { Plane = 1, Density = thin }, patch, patch with { Plane = 1, Density = new byte[9] }, patch with { Plane = 2 },
            patch with { Plane = 1, ExcludeSolidObjects = false, EdgeFade = 0f });
        return Batches(step, [Sown(world, false,
                Sow(new(3, 3f, 0.8f, 1.2f, -0.25f, [2f, 1f]), "gr\u00e4s", "bush"),
                Sow(new(-7, 4f, 0.5f, 3f, 0.125f, Three(1f, 0.5f, 3f)), "bush", "fern", "\ud83c\udf3f"),
                Sow(new(1, 5f, 1f, 1f, 0f, [1f]), "gone"), Sow(new(2, 6f, 1f, 1f, 0f, [1f]), "fern"),
                Sow(new(int.MinValue, 2.5f, 1.5f, 1.5f, 0f, [0.1f]), "gr\u00e4s"))],
            Ask(0, 0, 1, 1f), Ask(0, 0, 0, 0.5f));
    }

    /// <summary>The oracle checker allows no array from a table of constants.</summary>
    private static float[] Three(float first, float second, float third) => [first, second, third];

    /// <summary>A height for each corner of 17 by 17, so that no two plants stand on the same slope.</summary>
    private static uint[] Bumpy(int west, int south)
    {
        const int side = 17;
        var edits = new uint[side * side][];
        for (int i = 0; i < edits.Length; i++) edits[i] = At(west + i % side, south + i / side, 20 + i * i * 7 % 83);
        return Filled(20, edits);
    }

    private static TileCommand WithoutLayers(uint step)
    {
        uint[] bare = CoverOracle.World(Document(1, 1f, Block(0, 0, Earth(Filled(50)))), new Kind[0], [new Item[0]], new Layer[0]);
        return Batches(step, [Sown(bare, false, new uint[0][])], Ask(0, 0, 1, 1f));
    }

    /// <summary>The plant is exactly on tile 64, which is the north edge of its region.</summary>
    private static TileCommand NorthEdge(uint step) => Edges(step, new(new(0, 0), new(0, 1), 1f,
        Everywhere() with { OriginX = 30f, OriginZ = -64f, CellSize = 4f, Width = 2, Height = 2, Density = Solid(4) },
        new(72471, 4f, 1f, 1f, 0f, [1f]), 31, 64, 31, 65));

    /// <summary>The plant is at 1152 metres, the west edge of its region, which is on the tile before it.</summary>
    private static TileCommand WestEdge(uint step) => Edges(step, new(new(15, 0), new(14, 0), 1.2f,
        Everywhere() with { OriginX = 1152f, OriginZ = -53f, CellSize = 4f, Width = 2, Height = 2, Density = Solid(4) },
        new(5519, 4.8f, 1f, 1f, 0f, [1f]), 959, 43, 958, 43));

    /// <summary>Nothing, a solid, a roof and a solid beside the plant that fades it. The last four worlds list a model too long for the ring.</summary>
    private static TileCommand Edges(uint step, Edge edge)
    {
        const int kinds = 4;
        var worlds = new uint[2 * kinds][];
        uint[] soil = Earth(Filled(50)), upper = Bare(Unset());
        uint[] ground = Document(2, edge.TileSize, Block(edge.Region.Rx, edge.Region.Rz, soil, upper), Block(edge.Next.Rx, edge.Next.Rz, soil, upper));
        Layer layer = edge.Layer with { EdgeFade = 2f * edge.TileSize };
        for (int i = 0; i < worlds.Length; i++)
        {
            Item item = (i % kinds) switch
            {
                1 => Put('s', edge.X, edge.Z),
                2 => Put('r', edge.X, edge.Z, 0, 1),
                3 => Put('s', edge.BeyondX, edge.BeyondZ),
                _ => Put('d', edge.X, edge.Z),
            };
            worlds[i] = Sown(CoverOracle.World(ground, i < kinds ? Usual() : Longer(), [new Item[0], [item]], layer), i % kinds == 3,
                Sow(edge.Planting, "grass"));
        }
        return Batches(step, worlds, Ask(edge.Region.Rx, edge.Region.Rz, 1, 1f), Ask(edge.Next.Rx, edge.Next.Rz, 1, 1f));
    }

    private static Kind[] Longer()
    {
        Kind[] usual = Usual();
        return [usual[0], usual[1], usual[2], new('w', 63, 1, 0, false, null)];
    }

    /// <summary>Tiles of 1.2 metres. One door of the next region reaches in and one ends exactly at the edge, both only for the layer in the middle.</summary>
    private static TileCommand BroadTiles(uint step)
    {
        uint[] ground = Earth(Bumpy(46, 22));
        Layer patch = Everywhere() with { OriginX = -24f, OriginZ = 28.8f, CellSize = 12f, Width = 3, Height = 3, DoorClearance = 1f, EdgeFade = 1.5f };
        return Batches(step, [Sown(CoverOracle.World(Document(1, 1.2f, Block(-1, -1, ground), Block(0, -1, ground)), Usual(),
                [[Put('s', -10, -40), Put('s', -5, -30)], [Put('d', 1, -36), Put('d', 5, -28)]], patch,
                patch with { DoorClearance = 5.5f * 1.2f }, patch), false,
                Sow(new(98, 6f, 1f, 1f, 0f, [1f]), "bush"), Sow(new(99, 3.5f, 0.25f, 0.75f, 1f, [1f, 1f]), "bush", "fern"),
                Sow(new(97, 6f, 1f, 1f, 0f, [1f]), "bush"))],
            Ask(-1, -1, 1, 1f), Ask(-1, -1, 0, 0f));
    }

    /// <summary>The last regions whose addresses fit in 32 bits, then one step further, on both ends of both axes.</summary>
    private static TileCommand Ends(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        float finer = GroundRayOracle.Before(1f);
        return Lattices(step, Lay(last - 2, 0, 1f, 1f), Lay(last - 1, 0, 1f, 1f), Lay(0, least + 2, 1f, 1f), Lay(0, least + 1, 1f, 1f),
            Lay(least + 1, 0, 1f, 1f), Lay(least + 1, 0, 1f, finer), Lay(0, last - 1, 1f, 1f), Lay(0, last - 1, 1f, finer));
    }

    /// <summary>With this spacing the region at zero has 2,000 addresses on each axis and the next one has 2,001.</summary>
    private static TileCommand CandidateLimit(uint step)
    {
        const float spacing = 64f / 1997.3f;
        return Lattices(step, Lay(0, 0, 1f, spacing), Lay(1, 0, 1f, spacing), Lay(0, 1, 1f, spacing), Lay(1, 1, 1f, spacing), Lay(0, 0, 1f, 1e-5f),
            Lay(15, -16, 1.2f, 4.8f), Lay(-16, 15, 1.2f, 0.7f), Lay(3, 3, 0.01f, 0.1f), Lay(-3, 3, 1000f, 100f));
    }

    /// <summary>Two opposite edges round to one float, which counts before the spacing does. The last region ends past the last tile.</summary>
    private static TileCommand Vanishing(uint step)
    {
        const int last = int.MaxValue / Size, least = int.MinValue / Size;
        return Lattices(step, Lay(least, 0, 1f, 1f), Lay(0, least, 1f, 1f), Lay(least, 0, 1f, 1e-9f), Lay(0, least, 1f, 1e-9f),
            Lay(last, 0, 1f, 1f), Lay(0, last, 1f, 1f), Lay(last, 0, 1.2f, 1.2f), Lay(0, last, 1.2f, 1.2f));
    }

    /// <summary>Level ground, a change of the reference axis, tilts, both ends of scale and yaw, and two sines that differ from portable ones.</summary>
    private static TileCommand Matrices(uint step)
    {
        const float picked = 1f / 16_777_216f;
        Vector3 behind = new(-8f, 0.5f, 9f), slope = new(-1f, 2f, 0.5f);
        uint[][] rows =
        [
            Held(new(12.5f, 0.5f, -30.25f), new(0f, 1f, 0f), 1f, 0f, 0xbf800000, 0, 0, 0, 0, 0xbf800000),
            Held(new(-3.75f, 2.25f, 8.5f), new(0f, 1f, 0f), 1.2f, 1.5707964f, 0x3361496b, 0, 0x3f99999a, 0xbf99999a, 0, 0x3361496b),
            Held(new(64f, 1f, -64f), new(0.0447f, 1f, 0f), 1f, 0.7853982f, 0xbf34d6ba, 0x3d0155fd, 0x3f3504f3, 0xbf34d6ba, 0x3d0155fd, 0xbf3504f3),
            Held(new(64f, 1f, -64f), new(0.0448f, 1f, 0f), 1f, 0.7853982f, 0xbf34d684, 0x3d019fe8, 0xbf3504f3, 0x3f34d684, 0xbd019fe8, 0xbf3504f3),
            Held(new(100.5f, -7.5f, 3f), new(1f, 1f, 0f), 0.8f, 2.5f, 0xbead5608, 0x3ead5608, 0x3f2412ff, 0xbee80936, 0x3ee80936, 0xbef5225a),
            Held(new(-100.5f, 7.5f, 3f), new(0f, 1f, -1f), 3f, 4f, 0x3ffaffc8, 0xbfcd7e6c, 0xbfcd7e6c, 0x40114e5b, 0x3fb17bb4, 0x3fb17bb4),
            Held(new(0.25f, 0.125f, -0.5f), new(-3f, 1f, 2f), 0.25f, 5.5f, 0x3d71dfb2, 0xbe2e0c55, 0x3e31ba0d, 0xbe0c883a, 0xbe2ed1f7, 0xbdf6c6b6),
            Held(new(5f, 6f, 7f), new(-0.1f, 1f, 0.05f), 0.001f, 16_777_215 * picked * MathF.Tau, 0x39ea77f7, 0xae139326, 0x3a6a7802, 0xba690456,
                0xb8e90454, 0x39e9044a),
            Held(new(5f, 6f, 7f), new(0.3f, 1f, -0.2f), 1000f, 3.1415927f, 0x440aacd1, 0xb7f8bda2, 0x44500337, 0xc443ae88, 0x43a99743, 0x4402745c),
            Held(new(1048576.5f, -12.25f, -2097152f), new(0.2f, 1f, 0.3f), 0.5f, 3.7f, 0xbe5bbdfb, 0xbdb80618, 0x3ee299be, 0xbee226c8, 0x3e13482d,
                0xbe3d678d),
            Held(new(1152f, 0.75f, -51.875f), new(1f, 0.01f, 0.5f), 2f, 1.1f, 0x3ec86c20, 0x3fe423d5, 0xbf518c47, 0x3f4debac, 0xbf683b5e, 0xbfcb9929),
            Held(behind, slope, 1.5f, 1129 * picked * MathF.Tau, 0x3f2bdb54, 0x39a2408c, 0x3fabb2c4, 0xbf95dca7, 0xbf3b5f6f, 0x3f160b1f),
            Held(behind, slope, 1.5f, 5336 * picked * MathF.Tau, 0x3f2c542a, 0x3abfb695, 0x3fab9473, 0xbf95b9f2, 0xbf3b5f57, 0x3f169595),
        ];
        return TileOracleInput.Cover(step, Payload(TransformCover, rows, new uint[0]));
    }

    /// <summary>The six turned elements as they came out. The others are the scaled normal and the position on every platform.</summary>
    private static uint[] Held(Vector3 position, Vector3 slope, float scale, float yaw, uint m11, uint m12, uint m13, uint m31, uint m32, uint m33)
    {
        Vector3 normal = Vector3.Normalize(slope);
        return
        [
            Bits(position.X), Bits(position.Y), Bits(position.Z), Bits(normal.X), Bits(normal.Y), Bits(normal.Z), Bits(scale), Bits(yaw),
            m11, m12, m13, 0, Bits(normal.X * scale), Bits(normal.Y * scale), Bits(normal.Z * scale), 0,
            m31, m32, m33, 0, Bits(position.X), Bits(position.Y), Bits(position.Z), Bits(1f),
        ];
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        Channel[] answers = Read(input);
        var rows = new List<TileRow>();
        for (int i = 0; i < answers.Length; i++)
        {
            TileRow[] frame = WaterChannelOracle.Frame(answers[i]);
            for (int row = 0; row < frame.Length; row++) rows.Add(frame[row]);
        }
        return rows.ToArray();
    }

    /// <summary>The tables of every answer: instances, layers and models of a batch, or one row of a lattice or of a matrix.</summary>
    internal static Channel[] Read(in TileCommand input) => input.Word(0) switch
    {
        BuildCover => Batches(input),
        LayLattice => Lattices(input),
        TransformCover => Transforms(input),
        _ => throw new InvalidOperationException(),
    };

    private static Channel[] Batches(in TileCommand input)
    {
        Field[] fields = ReadFields(input, out Request[] requests);
        var answers = new Channel[fields.Length * requests.Length];
        for (int i = 0, differing = 0; i < answers.Length; i++)
        {
            Field field = fields[i / requests.Length];
            Request request = requests[i % requests.Length];
            if (i % requests.Length == 0) differing = 0;
            Placed[] objects = Found(field.Scene);
            Plant[][] direct = Build(field, request, objects);
            Key region = request.Region;
            Plant[][] captured = Build(field, request, Captured(objects, region.Rx * Size, region.Rz * Size, field.Scene.Layers,
                field.Scene.Placed.World.Heights.TileSize));
            if (!Same(direct, captured)) differing++;
            if (i % requests.Length == requests.Length - 1 && field.CapturedDiffers != differing > 0) throw new InvalidOperationException();
            answers[i] = Tables(field.Sowings, direct, request.Quality);
        }
        return answers;
    }

    private static Plant[][] Build(Field field, Request request, Placed[] objects)
    {
        Key region = request.Region;
        float tileSize = field.Scene.Placed.World.Heights.TileSize;
        var grown = new Plant[field.Sowings.Length][];
        for (int i = 0; i < grown.Length; i++)
        {
            Layer layer = field.Scene.Layers[i];
            Ground ground = Around(field.Scene, layer.Plane, region.Rx * Size - Margin, region.Rz * Size - Margin, Size + 2 * Margin);
            grown[i] = Grow(new(ground, layer, objects, request.Smooth), field.Sowings[i].Planting, AreaOf(region.Rx * Size, region.Rz * Size, tileSize));
        }
        return grown;
    }

    private static bool Same(Plant[][] left, Plant[][] right)
    {
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i].Length != right[i].Length) return false;
            for (int row = 0; row < left[i].Length; row++)
            {
                Vector3 one = left[i][row].Position, other = right[i][row].Position;
                if (one.X != other.X || one.Y != other.Y || one.Z != other.Z) return false;
            }
        }
        return true;
    }

    /// <summary>The model of an instance counts over the models of all layers.</summary>
    internal static Channel Tables(Sowing[] sowings, Plant[][] grown, float quality)
    {
        var layers = new TileRow[sowings.Length][];
        int models = 0, plants = 0;
        for (int i = 0; i < layers.Length; i++)
        {
            layers[i] = [Count(30, models), Count(31, sowings[i].Keys.Length), Count(32, plants), Count(33, grown[i].Length)];
            models += sowings[i].Keys.Length;
            plants += grown[i].Length;
        }
        var keys = new TileRow[models][];
        var instances = new TileRow[plants][];
        for (int i = layers.Length - 1; i >= 0; i--)
        {
            models -= sowings[i].Keys.Length;
            plants -= grown[i].Length;
            for (int row = 0; row < sowings[i].Keys.Length; row++)
                keys[models + row] = [TileRow.String(40, TileFieldType.RawUtf16LE, sowings[i].Keys[row])];
            for (int row = 0; row < grown[i].Length; row++) instances[plants + row] = Row(i, models, grown[i][row], quality);
        }
        return new(new TileRow[0], [instances, layers, keys]);
    }

    private static TileRow[] Row(int layer, int models, Plant plant, float quality) =>
    [
        Count(10, layer), Count(11, models + plant.Model), TileRow.Float(12, plant.Position.X), TileRow.Float(13, plant.Position.Y),
        TileRow.Float(14, plant.Position.Z), TileRow.Float(15, plant.Normal.X), TileRow.Float(16, plant.Normal.Y), TileRow.Float(17, plant.Normal.Z),
        TileRow.Float(18, plant.Scale), TileRow.Float(19, plant.Yaw), TileRow.Float(20, plant.Rank),
        new(21, TileFieldType.U8, plant.Rank < quality ? 1u : 0u),
    ];

    private static TileRow Count(uint id, int value) => new(id, TileFieldType.U32, (uint)value);

    private static Channel[] Lattices(in TileCommand input)
    {
        Span[] spans = ReadSpans(input);
        var answers = new Channel[spans.Length];
        for (int i = 0; i < answers.Length; i++)
        {
            Key region = spans[i].Region;
            try
            {
                answers[i] = Laid(CoverBatchOracle.Lay(AreaOf(region.Rx * Size, region.Rz * Size, spans[i].TileSize), spans[i].Spacing));
            }
            catch (ArgumentException)
            {
                answers[i] = Unlaid();
            }
        }
        return answers;
    }

    internal static Channel Laid(Lattice scan) => Alone(new(50, TileFieldType.U8, scan.LastX < scan.FirstX ? Empty : Addresses),
        Address(51, scan.FirstX), Address(52, scan.LastX), Address(53, scan.FirstZ), Address(54, scan.LastZ));

    internal static Channel Unlaid() => Alone(new(50, TileFieldType.U8, Refused), Address(51, 0), Address(52, 0), Address(53, 0), Address(54, 0));

    private static TileRow Address(uint id, int value) => new(id, TileFieldType.I32, (uint)value);

    private static Channel Alone(params TileRow[] row) => new(row, new TileRow[0][][]);

    private static Channel[] Transforms(in TileCommand input)
    {
        Turned[] rows = ReadTurned(input);
        var answers = new Channel[rows.Length];
        for (int i = 0; i < answers.Length; i++) answers[i] = Matrix(rows[i], rows[i].Matrix);
        return answers;
    }

    /// <summary>The elements that no sine reaches in full, and for the others whether they are within three steps of the held ones. The native replay allows one, so both sides are at most four apart.</summary>
    internal static Channel Matrix(Turned row, float[] matrix)
    {
        float step = GroundRayOracle.After(row.Plant.Scale) - row.Plant.Scale;
        var fields = new TileRow[matrix.Length];
        for (int i = 0; i < fields.Length; i++)
            fields[i] = i % MatrixSide != 3 && (i / MatrixSide == 0 || i / MatrixSide == 2)
                ? new((uint)(60 + i), TileFieldType.U8, MathF.Abs(matrix[i] - row.Matrix[i]) <= 3f * step ? 1u : 0u)
                : TileRow.Float((uint)(60 + i), matrix[i]);
        return Alone(fields);
    }

    internal static Field[] ReadFields(in TileCommand input, out Request[] requests)
    {
        int at = 1;
        var fields = new Field[Next(input, ref at)];
        for (int i = 0; i < fields.Length; i++)
        {
            Scene scene = ReadScene(input, ref at);
            var sowings = new Sowing[scene.Layers.Length];
            for (int layer = 0; layer < sowings.Length; layer++) sowings[layer] = ReadSowing(input, ref at);
            fields[i] = new(scene, sowings, Next(input, ref at) != 0);
        }
        const int words = 4;
        requests = new Request[(input.Payload.Length / sizeof(uint) - at) / words];
        for (int i = 0; i < requests.Length; i++) requests[i] = new(Coord(input, ref at), Next(input, ref at) != 0, Real(input, ref at));
        return fields;
    }

    private static Sowing ReadSowing(in TileCommand input, ref int at)
    {
        int seed = Next(input, ref at);
        float spacing = Real(input, ref at), least = Real(input, ref at), most = Real(input, ref at), offset = Real(input, ref at);
        var keys = new string[Next(input, ref at)];
        var weights = new float[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = PlanOracle.ReadText(input, ref at)!;
            weights[i] = Real(input, ref at);
        }
        return new(new(seed, spacing, least, most, offset, weights), keys);
    }

    internal static Span[] ReadSpans(in TileCommand input)
    {
        int at = 1;
        var spans = new Span[Next(input, ref at)];
        for (int i = 0; i < spans.Length; i++) spans[i] = new(Coord(input, ref at), Real(input, ref at), Real(input, ref at));
        return spans;
    }

    internal static Turned[] ReadTurned(in TileCommand input)
    {
        int at = 1;
        var rows = new Turned[Next(input, ref at)];
        for (int i = 0; i < rows.Length; i++)
        {
            Vector3 position = Point(input, ref at), normal = Point(input, ref at);
            var plant = new Plant(position, normal, Real(input, ref at), Real(input, ref at), 0f, 0);
            var matrix = new float[MatrixSide * MatrixSide];
            for (int cell = 0; cell < matrix.Length; cell++) matrix[cell] = Real(input, ref at);
            rows[i] = new(plant, matrix);
        }
        return rows;
    }

    private static Vector3 Point(in TileCommand input, ref int at) => new(Real(input, ref at), Real(input, ref at), Real(input, ref at));

    private static uint[] Ask(int rx, int rz, uint smooth, float quality) => [Word(rx), Word(rz), smooth, Bits(quality)];

    private static uint[] Lay(int rx, int rz, float tileSize, float spacing) => [Word(rx), Word(rz), Bits(tileSize), Bits(spacing)];

    private static uint[] Sow(Planting planting, params string[] keys)
    {
        var models = new uint[keys.Length][];
        for (int i = 0; i < keys.Length; i++) models[i] = Join(PlanOracle.Text(keys[i]), [Bits(planting.Weights[i])]);
        return Join([Word(planting.Seed), Bits(planting.Spacing), Bits(planting.ScaleMin), Bits(planting.ScaleMax), Bits(planting.RootOffset)],
            MapOracle.Counted(models));
    }

    private static uint[] Sown(uint[] world, bool capturedDiffers, params uint[][] sowings) => Join(world, Join(sowings), [capturedDiffers ? 1u : 0u]);

    private static TileCommand Batches(uint step, uint[][] worlds, params uint[][] requests) =>
        TileOracleInput.Cover(step, Payload(BuildCover, worlds, Join(requests)));

    private static TileCommand Lattices(uint step, params uint[][] spans) => TileOracleInput.Cover(step, Payload(LayLattice, spans, new uint[0]));
}
