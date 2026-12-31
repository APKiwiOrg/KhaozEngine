using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

/// <summary>Compares the object boxes and walk decks that physics builds with the frozen rows of the shared tile trace.</summary>
public sealed class TileAuthoredProjectionTests
{
    private const int First = 20200, Count = 10, NoList = -1;

    private readonly record struct Query(RegionCoord Region, float Thickness);

    /// <summary>One collider by the values both sides show. The bits are the centre, the orientation and the half extents.</summary>
    private readonly record struct Row(int Step, int Call, TileColliderKind Kind, string Owner, string Bits);

    private readonly record struct Answer(Row[] Boxes, Row[] Decks, (Type Type, string? Parameter)? Failure);

    [Fact, Trait("Category", "NativePhysics")]
    public void AuthoredRowsMatchPinnedPosesAndShapes()
    {
        var commands = Steps("tiles.trace", stream => { stream.Word(); return stream.Take(stream.Word()); });
        var frames = Steps("tiles.expected", ReadFields);
        var skipped = new List<(int Step, int Rx, int Rz)>();
        foreach (int step in Enumerable.Range(First, Count))
        {
            var words = new Stream(commands[step]);
            var answers = new Queue<(int Id, byte[]? Value)>(frames[step]);
            Assert.Equal(3, words.Word());
            var worlds = Enumerable.Range(0, words.Word()).Select(_ => ReadWorld(words)).ToArray();
            var queries = new List<Query>();
            while (!words.Ended)
            {
                var region = new RegionCoord(words.Word(), words.Word());
                Assert.Equal(0, words.Word());
                queries.Add(new(region, words.Real()));
            }
            int call = 0;
            foreach (var (document, catalogs, broken) in worlds)
            {
                // A failure of an empty object slot or a short layer is test_tiles_trace's alone, since no C# world holds either.
                var split = queries.Select(query => (Query: query, Answer: ReadAnswer(answers, query.Region))).ToArray()
                    .ToLookup(row => broken.Contains(row.Query.Region) && row.Answer.Failure?.Type is { } type &&
                        (type == typeof(IndexOutOfRangeException) || type == typeof(NullReferenceException)));
                skipped.AddRange(split[true].Select(row => (step, row.Query.Region.Rx, row.Query.Region.Rz)));
                var asked = split[false].ToArray();
                for (int at = 0, end; at < asked.Length; at = end, call++)
                {
                    // One build lists the boxes of every region it is given before the first deck. A failure ends a build, so it has its own.
                    for (end = at + 1; asked[at].Answer.Failure is null && end < asked.Length && asked[end].Answer.Failure is null &&
                        asked[end].Query.Thickness.Equals(asked[at].Query.Thickness);) end++;
                    var (thickness, regions) = (asked[at].Query.Thickness, asked[at..end].Select(row => row.Query.Region).ToArray());
                    var wanted = asked[at..end].Select(row => row.Answer).ToArray();
                    Row[] built = [];
                    var error = Record.Exception(() => built = Build(document, catalogs, regions, thickness));
                    (Type, string?)? thrown = error is null ? null : (error.GetType(), (error as ArgumentException)?.ParamName);
                    Assert.Equal((step, call, wanted[0].Failure), (step, call, thrown));
                    Assert.Equal(wanted.SelectMany(answer => answer.Boxes).Concat(wanted.SelectMany(answer => answer.Decks))
                        .Select(row => row with { Step = step, Call = call }), built.Select(row => row with { Step = step, Call = call }));
                }
            }
            Assert.Empty(answers);
        }
        Assert.Equal([(20205, 0, 0), (20205, 4, 0)], skipped);
    }

    private static Row[] Build(TileWorldDocument document, TileWorldCatalogs catalogs, RegionCoord[] regions, float thickness)
    {
        var defaults = new TileColliderOptions();
        // The trace's invalid thicknesses suppress decks. The full list needs a valid thickness even to read boxes.
        bool compareDecks = float.IsFinite(thickness) && thickness > 0f;
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        var rows = TileNativeColliderRows.Read(hold, defaults.WallThickness, document.PlaneHeight,
            compareDecks ? thickness : defaults.WalkSurfaceThickness).Rows;
        var grouped = rows.ToLookup(row => ((TileColliderKind)row.Kind, row.Region));
        var boxes = regions.SelectMany(region => grouped[(TileColliderKind.Object, region)]);
        var decks = compareDecks ? regions.SelectMany(region => grouped[(TileColliderKind.WalkSurface, region)]) : [];
        return [.. boxes.Concat(decks).Select(row =>
        {
            var (centre, turn, half) = (row.Position, row.Orientation, row.HalfExtents);
            return new Row(0, 0, (TileColliderKind)row.Kind, FormattableString.Invariant($"placed/{row.ObjectId}"),
                Bits([centre.X, centre.Y, centre.Z, turn.X, turn.Y, turn.Z, turn.W, half.X, half.Y, half.Z]));
        })];
    }

    private static string Bits(float[] values) => string.Join(' ', values.Select(value => BitConverter.SingleToUInt32Bits(value).ToString("x8")));

    /// <summary>The two counts and the rows of one region, or the two fields of a failure.</summary>
    private static Answer ReadAnswer(Queue<(int Id, byte[]? Value)> fields, RegionCoord region)
    {
        if (fields.Peek().Id == 900)
        {
            Type type = Field(900)![0] switch
            {
                1 => typeof(ArgumentOutOfRangeException), 2 => typeof(IndexOutOfRangeException), 3 => typeof(NullReferenceException),
                var other => throw new InvalidDataException($"Unknown outcome {other}."),
            };
            return new([], [], (type, Field(901) is { } name ? Encoding.UTF8.GetString(name) : null));
        }
        int boxes = Whole(1), decks = Whole(2);
        return new([.. Enumerable.Range(0, boxes).Select(_ => Next())], [.. Enumerable.Range(0, decks).Select(_ => Next())], null);

        byte[]? Field(int id)
        {
            var (found, value) = fields.Dequeue();
            Assert.Equal(id, found);
            return value;
        }

        int Whole(int id) => BinaryPrimitives.ReadInt32LittleEndian(Field(id));

        // The two slots name rows of the projection, which no collider keeps.
        Row Next()
        {
            var kind = (TileColliderKind)Field(3)![0];
            Assert.Equal((region.Rx, region.Rz, 0), (Whole(4), Whole(5), Whole(6)));
            _ = (Field(7), Field(8));
            long id = BinaryPrimitives.ReadInt64LittleEndian(Field(9));
            float[] metres = [.. Enumerable.Range(10, 10).Select(field => BinaryPrimitives.ReadSingleLittleEndian(Field(field)))];
            return new(0, 0, kind, $"placed/{id}", Bits([.. metres[..3], .. metres[6..], .. metres[3..6]]));
        }
    }

    private static (TileWorldDocument Document, TileWorldCatalogs Catalogs, HashSet<RegionCoord> Broken) ReadWorld(Stream words)
    {
        var broken = new HashSet<RegionCoord>();
        var document = new TileWorldDocument { PlaneCount = words.Word(), PlaneHeight = words.Real(), TileSize = words.Real() };
        var regions = new TileRegion[words.Word()];
        for (int i = 0; i < regions.Length; i++)
        {
            regions[i] = document.GetOrCreateRegion(new(words.Word(), words.Word()));
            Assert.Equal(words.Word(), regions[i].Planes.Length);
            foreach (var plane in regions[i].Planes)
            {
                var heights = words.Layer();
                if (heights is not null && heights.Length != TileRegion.TileCount)
                {
                    // A layer of the length of a region stands in, padded with what an absent one reads as.
                    broken.Add(regions[i].Coord);
                    Array.Resize(ref heights, TileRegion.TileCount);
                }
                plane.Heights = heights is null ? null : new(heights);
                for (int layer = 0; layer < 5; layer++) Assert.Null(words.Layer());
            }
        }
        var listed = Enumerable.Range(0, words.Word()).Select(_ => new
        {
            Id = words.Key()!, SizeX = words.Word(), SizeZ = words.Word(), Offset = words.Real(), Roof = words.Word() != 0,
        }).ToArray();
        var catalogs = TileWorldCatalogs.LoadJson(JsonSerializer.Serialize(new
        {
            materials = Array.Empty<object>(), archetypes = listed.Select(row => new { id = row.Id, name = "keyed", meshRef = "keyed.glb" }),
        }), "keyed");
        foreach (var region in regions)
            for (int left = words.Word(); left > 0; left--)
            {
                bool empty = words.Word() == 0;
                // An object with a key that no catalog has stands in an empty slot, so the slots behind it keep their numbers.
                if (empty) broken.Add(region.Coord);
                region.Objects.Add(empty ? new TileObject { ArchetypeId = "no such archetype" } : new()
                {
                    Id = words.Word(), ArchetypeId = words.Key()!, X = words.Word(), Z = words.Word(), Plane = words.Word(), Rotation = words.Word(),
                });
            }
        var archetypes = listed.Select(row => catalogs.Archetypes[row.Id]).ToArray();
        foreach (var (row, archetype) in listed.Zip(archetypes))
        {
            (archetype.SizeX, archetype.SizeZ, archetype.YawOffsetDegrees, archetype.IsRoof) = (row.SizeX, row.SizeZ, row.Offset, row.Roof);
            archetype.WalkSurfaces = words.List(() =>
            {
                var (height, given) = (words.Real(), words.Word());
                return new TileWalkSurface { Height = height, MinX = Extent(1), MaxX = Extent(2), MinZ = Extent(4), MaxZ = Extent(8) };

                float? Extent(int bit) => words.Real() is var value && (given & bit) != 0 ? value : null;
            });
        }
        foreach (var archetype in archetypes)
        {
            archetype.CollisionKind = (TileCollisionKind)words.Word();
            archetype.CollisionBoxes = words.List(() => new TileCollisionBox
            {
                MinX = words.Real(), MaxX = words.Real(), MinY = words.Real(), MaxY = words.Real(), MinZ = words.Real(), MaxZ = words.Real(),
                YawDegrees = words.Real(),
            });
            if (archetype.CollisionKind is TileCollisionKind.Solid or TileCollisionKind.Diagonal &&
                archetype.CollisionBoxes is not { Count: > 0 })
                archetype.CollisionKind = TileCollisionKind.None;
            archetype.CollisionHeight = 1f;
        }
        return (document, catalogs, broken);
    }

    /// <summary>The bodies of this test's steps in one shared fixture stream, by step.</summary>
    private static Dictionary<int, T> Steps<T>(string name, Func<Stream, T> read)
    {
        var stream = new Stream(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tiles", name)));
        Assert.True("KETT"u8.SequenceEqual(stream.Take(4)));
        Assert.Equal(1, stream.Word());
        stream.Take(20);
        var steps = new Dictionary<int, T>();
        for (int left = stream.Word(); left > 0; left--)
        {
            int step = stream.Word();
            var body = read(stream);
            if (step / 100 == First / 100) steps.Add(step, body);
        }
        Assert.True(stream.Ended);
        Assert.Equal(Enumerable.Range(First, Count), steps.Keys.Order());
        return steps;
    }

    private static (int Id, byte[]? Value)[] ReadFields(Stream stream)
    {
        var fields = new (int Id, byte[]? Value)[stream.Word()];
        for (int i = 0; i < fields.Length; i++)
        {
            int id = stream.Word();
            bool present = stream.Take(2)[1] != 0;
            byte[] value = stream.Take(stream.Word());
            fields[i] = (id, present ? value : null);
        }
        return fields;
    }

    /// <summary>Little-endian words, with the lists and layers of a world payload.</summary>
    private sealed class Stream(byte[] bytes)
    {
        private int _at;

        internal bool Ended => _at == bytes.Length;

        internal byte[] Take(int count) => bytes[_at..(_at += count)];

        internal int Word() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal float Real() => BitConverter.Int32BitsToSingle(Word());

        internal string? Key() => Word() switch { -1 => null, 0 => "", var unit => ((char)unit).ToString() };

        internal short[]? Layer()
        {
            int length = Word();
            if (length == NoList) return null;
            var values = new short[length];
            Array.Fill(values, (short)Word());
            for (int left = Word(); left > 0; left--) values[Word()] = (short)Word();
            return values;
        }

        internal List<T>? List<T>(Func<T> read) where T : class
        {
            int length = Word();
            if (length == NoList) return null;
            var slots = new List<T>();
            for (; length > 0; length--) slots.Add(Word() == 0 ? null! : read());
            return slots;
        }
    }
}
