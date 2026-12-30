using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapSceneReachCases
{
    internal static IEnumerable<(string Name, byte[] Bytes)> Directed()
    {
        yield return ("opaque", [0x4c, 0x43, 0x45]);
        yield return ("header-only", [0x4c, 0x43, 0x45, 0x4b]);
        yield return ("version", Make(writer => Leaf(writer, 3, 2), 2));
        for (byte kind = 1; kind <= 5; kind++)
            yield return ($"shape-{kind}", Make(writer => Leaf(writer, kind, 3)));
        yield return ("unknown", Make(writer => writer.Write((byte)7)));
        yield return ("empty", Make(writer => { writer.Write((byte)1); writer.Write(0); }));
        yield return ("oversized", Make(writer => { writer.Write((byte)1); writer.Write(int.MaxValue); Leaf(writer, 1, 2); }));
        yield return ("negative-count", Make(writer => { writer.Write((byte)2); writer.Write(-1); Leaf(writer, 2, 2); }));
        yield return ("mesh-index", Make(writer => Leaf(writer, 2, 2, -1)));
        yield return ("mesh-indices", Make(writer => Leaf(writer, 2, 2, indices: 2)));
        yield return ("negative-extent", Make(writer => Leaf(writer, 3, -2)));
        yield return ("nonfinite", Make(writer => Leaf(writer, 4, float.NaN)));
        yield return ("trailing", [.. Make(writer => Leaf(writer, 4, 3)), 0]);
        yield return ("nested-16", Make(writer => Nested(writer, 16)));
        yield return ("nested-17", Make(writer => Nested(writer, 17)));
        yield return ("empty-compound", Make(writer => { writer.Write((byte)5); writer.Write(0); }));
    }

    internal static IEnumerable<(string Name, byte[] Bytes)> Seeded()
    {
        for (int seed = 0; seed < 80; seed++)
        {
            var random = new Random(66103 + seed);
            var bytes = Make(writer =>
            {
                writer.Write((byte)5);
                int children = random.Next(1, 5);
                writer.Write(children);
                for (int child = 0; child < children; child++)
                {
                    Frame(writer, random.Next(-1000, 1000) / 16f);
                    Leaf(writer, (byte)random.Next(1, 6), random.Next(1, 128) / 8f);
                }
            });
            for (int damage = 0; damage < seed % 4; damage++)
                bytes[random.Next(4, bytes.Length)] ^= (byte)random.Next(1, 256);
            yield return (seed.ToString("000", CultureInfo.InvariantCulture), bytes);
        }
    }

    static byte[] Make(Action<BinaryWriter> write, byte version = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x4b45434c);
        writer.Write(version);
        write(writer);
        return stream.ToArray();
    }

    static void Nested(BinaryWriter writer, int depth)
    {
        for (int index = 0; index < depth; index++)
        {
            writer.Write((byte)5);
            writer.Write(1);
            Frame(writer, index / 2f);
        }
        Leaf(writer, 3, 2);
    }

    static void Frame(BinaryWriter writer, float offset)
    {
        writer.Write(offset); writer.Write(offset / 2); writer.Write(1f);
        writer.Write(0.25f); writer.Write(-0.5f); writer.Write(0.75f); writer.Write(1.5f);
    }

    static void Leaf(BinaryWriter writer, byte tag, float scale, int firstIndex = 0, int indices = 3)
    {
        writer.Write(tag);
        switch (tag)
        {
            case 1:
            case 2:
                writer.Write(3);
                for (int index = 0; index < 3; index++)
                {
                    writer.Write(scale * index); writer.Write(scale / 2); writer.Write(-scale * index);
                }
                if (tag == 2)
                {
                    writer.Write(indices);
                    for (int index = 0; index < indices; index++) writer.Write(index == 0 ? firstIndex : index);
                }
                break;
            case 3:
            case 4:
                writer.Write(scale); writer.Write(1.25f);
                if (tag == 4) writer.Write(0.5f);
                break;
            case 5:
                writer.Write(2);
                Frame(writer, 1);
                Leaf(writer, 4, scale);
                Frame(writer, -4);
                Leaf(writer, 1, scale * 2);
                break;
        }
    }
}
