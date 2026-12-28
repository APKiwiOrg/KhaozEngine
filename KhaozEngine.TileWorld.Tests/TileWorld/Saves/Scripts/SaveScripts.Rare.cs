using System;
using System.Globalization;
using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static partial class SaveScripts
{
    static readonly (string Name, string Text)[] Texts =
    [
        ("one letter", "a"),
        ("quotes and markup", "\"'`<>&=+;%"),
        ("slashes", "\\a\\\\b/c"),
        ("controls", string.Concat(Enumerable.Range(0, 32).Select(i => (char)i)) + "x"),
        ("delete and high controls", "\u007f\u0080\u0085\u009f"),
        ("latin", "\u00e9\u00df\u0131\u0130 \u0061\u0301"),
        ("cjk", "\u6f22\u5b57\u304b"),
        ("right to left", "\u202e\u05d0\u0627"),
        ("emoji", "\ud83d\ude00 \ud83d\udc69\u200d\ud83d\udcbb"),
        ("spaces and separators", " \u00a0\u2003\u2028\u2029\ufeff "),
        ("noncharacters", "\uffff\ufffe\udbff\udfff"),
        ("a high half alone", "a\ud800b"),
        ("a low half alone", "a\udc00b"),
        ("halves the wrong way round", "\udc00\ud800"),
        ("a high half at the end", "a\ud83d"),
        ("long", string.Concat(Enumerable.Repeat("long \u00e9 \ud83d\ude00\\", 9000))),
    ];

    static void Rare(SaveCases cases, string format1)
    {
        void Case(string name, Action<SaveCase> script) => cases.Add($"rare/{name}", script);

        foreach ((string name, string text) in Texts)
            Case($"text/{name}", c =>
            {
                TileWorldDocument doc = One();
                TileRegion region = doc.GetRegion(Home)!;
                doc.Id = doc.DisplayName = text;
                doc.CatalogPaths.Add(text);
                region.Objects.Add(new TileObject { Id = 1, ArchetypeId = text, Tags = [text, "b", text] });
                region.Markers.Add(new TileMarker { Name = text, X = 1, Tags = [text] });
                c.Try("foliage", () => doc.SetFoliageLayer(new TileFoliageLayer(text, 0, 0f, 0f, 1f, 1, 1, [1], 1, 1f, 1f, 1f, 0f, [new TileFoliageArchetype(text, 1f)])));
                c.Try("clearance", () => doc.SetClearance(new TileClearanceSettings("root", 0.1f, text, [new TileClearanceRule(text, [text], ["a", text])])));
                c.Try("mesh root", () => doc.SetClearance(doc.Clearance!.With(text, 0.1f, text)));
                c.Save("saved", doc);
                c.Load("loaded");
                c.SavePrefab("prefab", new TilePrefab { Name = text, Width = 1, Height = 1, PlaneCount = 1, Planes = [null], Objects = [new TilePrefabObject { ArchetypeId = text, Tags = [text] }], Markers = [new TilePrefabMarker { Name = text }] });
                c.LoadPrefab("prefab loaded");
            });
        Case("text/nothing", c =>
        {
            TileWorldDocument doc = One();
            TileRegion region = doc.GetRegion(Home)!;
            doc.Id = "";
            doc.CatalogPaths.Add("");
            region.Objects.Add(new TileObject { Tags = ["", null!] });
            region.Markers.Add(new TileMarker { Name = "", Tags = [""] });
            c.Save("empty", doc);
            doc.Id = null!;
            doc.DisplayName = null!;
            doc.CatalogPaths.Add(null!);
            region.Objects.Add(new TileObject { ArchetypeId = null!, Id = 2 });
            region.Dirty = true;
            c.Save("null", doc);
            c.Load("null loaded");
        });
        Case("text/two names that become one", c =>
        {
            TileWorldDocument doc = One();
            doc.SetMarker("a\ud800", 1, 1, 0);
            doc.SetMarker("a\ud801", 2, 1, 0);
            c.Save("saved", doc);
            c.Load("loaded");
        });

        foreach (float value in (float[])[0f, -0f, 1f, -1f, 0.1f, 1f / 3f, 1e-7f, 1.5e-10f, 1e-5f, 9.9e-5f, 1e-4f, 123456.79f, 16777216f, 999999900f, 1e9f, 1e15f, 9.999999e20f, 1e21f, float.MaxValue, float.MinValue, 1.17549435E-38f])
            Case($"float/{value.ToString("R", CultureInfo.InvariantCulture)}", c => Number(c, value));
        Case("float/smallest", c => Number(c, float.Epsilon));
        Case("float/a high NaN", c => Number(c, BitConverter.Int32BitsToSingle(0x7fc00123)));
        Case("float/infinity", c => Number(c, float.PositiveInfinity));

        Case("float/three hundred layers of random numbers", c =>
        {
            TileWorldDocument doc = One();
            var dice = new SaveDice(77);
            float Above() => dice.Number() is var number && number != 0f ? Math.Abs(number) : 1f;
            for (int i = 0; i < 300; i++)
            {
                float one = Above(), other = Above();
                doc.SetFoliageLayer(new TileFoliageLayer($"{i}", 0, dice.Number(), dice.Number(), Above(), 1, 1, [1], i, Above(), Math.Min(one, other), Math.Max(one, other), dice.Number(),
                    [new TileFoliageArchetype("a", Above())], doorClearance: Math.Abs(dice.Number()), edgeFade: Math.Abs(dice.Number())));
            }
            c.Save("saved", doc);
            c.Load("loaded");
        });

        Case("integers", c =>
        {
            foreach (long id in (long[])[0, -1, long.MaxValue, long.MinValue, 9007199254740993])
            {
                TileWorldDocument doc = One();
                doc.NextObjectId = id;
                doc.GetRegion(Home)!.Objects.Add(new TileObject { Id = id, ArchetypeId = "crate" });
                c.Save($"{id}", doc);
                c.Load($"{id} loaded");
            }
            TileWorldDocument last = One();
            last.NextObjectId = long.MaxValue;
            c.Try("past the last id", () => (last.AddObject("crate", 0, 0, 0, 0), last.AddObject("crate", 1, 0, 0, 0)).ToString());
            c.Save("past the last id", last);
        });
        Case("rotations", c =>
        {
            TileWorldDocument doc = One();
            foreach (int rotation in (int[])[4, 7, -1, -2, int.MaxValue, int.MinValue]) doc.GetRegion(Home)!.Objects.Add(new TileObject { Id = rotation, ArchetypeId = "crate", Rotation = rotation });
            c.Save("saved", doc);
            c.Load("loaded");
        });
        Case("foliage integers", c =>
        {
            TileWorldDocument doc = One();
            foreach (int seed in (int[])[int.MinValue, int.MaxValue])
                doc.SetFoliageLayer(new TileFoliageLayer($"seed {seed}", 0, 0f, 0f, 1f, 2, 2, [0, 255, 254, 1], seed, 1f, 1f, 1f, 0f, [new TileFoliageArchetype("a", 1f)], [65535, 1, 300, 1]));
            c.Save("saved", doc);
            c.Load("loaded");
        });
        Layers(Case);
    }

    static TileWorldDocument One()
    {
        var doc = new TileWorldDocument { Id = "one", PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        return doc;
    }

    static void Number(SaveCase c, float value)
    {
        TileWorldDocument doc = One();
        doc.TileSize = value;
        c.Save("tile size", doc, refusal: new(null, "tileSize"));
        c.Load("tile size loaded");
        doc.TileSize = 1f;
        doc.PlaneHeight = value;
        doc.SetUnderlay(0, 0, 0, 3);
        c.Save("plane height", doc, refusal: new(null, "planeHeight"));
        c.Load("plane height loaded");
        doc.PlaneHeight = 1f;
        void Foliage(string step, Func<TileFoliageLayer> layer)
        {
            c.Try(step, () => doc.SetFoliageLayer(layer()));
            c.Save(step, doc);
        }
        Foliage("origin and root", () => new TileFoliageLayer("a", 0, value, -value, 1f, 1, 1, [1], 1, 1f, 1f, 1f, value, [new TileFoliageArchetype("a", 1f)]));
        Foliage("cell, spacing and weight", () => new TileFoliageLayer("b", 0, 0f, 0f, value, 1, 1, [1], 1, value, 1f, 1f, 0f, [new TileFoliageArchetype("a", value)]));
        Foliage("scales, door and fade", () => new TileFoliageLayer("c", 0, 0f, 0f, 1f, 1, 1, [1], 1, 1f, value, value, 0f, [new TileFoliageArchetype("a", 1f)], doorClearance: value, edgeFade: value));
        c.Try("tolerance", () => doc.SetClearance(new TileClearanceSettings("a", 0.1f, null, [new TileClearanceRule("a", ["a"], ["a"], value)])));
        c.Try("cell", () => doc.SetClearance(new TileClearanceSettings("a", value, null, doc.Clearance?.Rules)));
        c.Save("clearance", doc);
        c.Load("loaded");
    }

    static void Layers(Action<string, Action<SaveCase>> make)
    {
        void Case(string name, Action<TilePlaneData, TilePlaneData> fill) => make($"layers/{name}", c =>
        {
            var doc = new TileWorldDocument { Id = "layers", PlaneCount = 2 };
            TileRegion region = doc.GetOrCreateRegion(Home);
            c.Try("assign layers", () => fill(region.Plane(0), region.Plane(1)));
            c.Save("saved", doc);
            c.Load("loaded");
        });
        static T[] All<T>(T value, int count = TileRegion.TileCount) => [.. Enumerable.Repeat(value, count)];
        static T[] Only<T>(int index, T value)
        {
            var values = new T[TileRegion.TileCount];
            values[index] = value;
            return values;
        }
        static short[] Steps() => [.. Enumerable.Range(0, TileRegion.TileCount).Select(i => (short)(i * 16 - 32768))];

        Case("all zero", (ground, above) =>
        {
            (ground.Heights, above.Heights) = ([.. All<short>(0)], [.. All<short>(0)]);
            (ground.Underlay, ground.Overlay, above.Underlay) = ([.. All<ushort>(0)], [.. All<ushort>(0)], [.. All<ushort>(0)]);
            (ground.OverlayShape, ground.OverlayRotation, ground.Settings) = ([.. All<byte>(0)], [.. All<byte>(0)], [.. All<byte>(0)]);
        });
        Case("all the same", (ground, above) =>
        {
            (ground.Heights, above.Heights) = ([.. All<short>(-1)], [.. All(short.MinValue)]);
            (ground.Underlay, ground.Overlay) = ([.. All<ushort>(1)], [.. All(ushort.MaxValue)]);
            (ground.OverlayShape, ground.OverlayRotation, ground.Settings) = ([.. All<byte>(1)], [.. All<byte>(3)], [.. All(byte.MaxValue)]);
        });
        Case("only the first", (ground, above) =>
        {
            (ground.Heights, ground.Underlay, above.Overlay, above.Settings) = ([.. Only<short>(0, 1)], [.. Only<ushort>(0, 256)], [.. Only<ushort>(0, 1)], [.. Only<byte>(0, 128)]);
        });
        Case("only the last", (ground, above) =>
        {
            (ground.Heights, ground.Underlay, above.Overlay, above.Settings) = ([.. Only<short>(4095, 256)], [.. Only<ushort>(4095, 1)], [.. Only<ushort>(4095, 32768)], [.. Only<byte>(4095, 1)]);
        });
        Case("every height", (ground, _) => ground.Heights = [.. Steps()]);
        Case("only above", (_, above) => above.OverlayRotation = [.. Only<byte>(2000, 200)]);
        foreach (int count in (int[])[0, 1, 4095, 4097])
            Case($"{count} values", (ground, _) => (ground.Heights, ground.Underlay, ground.Settings) = ([.. All<short>(5, count)], [.. All<ushort>(5, count)], [.. All<byte>(5, count)]));
    }
}
