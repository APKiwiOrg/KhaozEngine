using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.PlacementOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Everything that the frozen TileWorldClearance.Check settles before it loads a mesh.</summary>
internal static class PlanOracle
{
    internal const uint First = 22300;
    internal const int PlanOperation = 7, NoText = -1, NoList = -1;
    private const int NoPiece = -1;

    internal readonly record struct Rule(string[] Subjects, string[] Obstacles);

    /// <summary>The key is the one the catalogs list it under, and the id is its own.</summary>
    internal readonly record struct Kind(int Key, string? Id, string? MeshRef, string?[]? Tags);

    /// <summary>One slot of a region, with its key as the only word. A slot without words is a null object.</summary>
    internal readonly record struct Slot(int[]? Words, string?[]? Tags)
    {
        internal int Key => Words![0];
    }

    internal readonly record struct Area(Key Coord, Slot[] Slots);

    /// <summary>Rules are null without settings.</summary>
    internal readonly record struct Scene(string? Waiver, Rule[]? Rules, Kind[] Kinds, Area[] Regions);

    internal readonly record struct Placed(long Id, int Piece);

    internal static TileCommand[] Cases()
    {
        uint[] near = Over(["s"], ["o"]);
        uint[] pair = Kinds(Row('a', "a", "a", "s"), Row('b', "b", "b", "o"));
        uint[] holed = Regions(Region(0, 0, Put('a'), Hole(), Put('b')));
        uint[] marked = Kinds(Row('a', "a", "a", "s"), Row('b', "b", "b", "o", "w"));
        uint[] tagged = Regions(Region(0, 0, Put('a', "w"), Put('a', null, "W"), Put('b', "o", "w"), Put('b', new string[0]), Put('b')));
        uint[] twins = Kinds(Row('p', "x", "p", "s"), Row('q', "x", "q", "o"), Row('r', "r", "r", "o"));
        uint[] strays = Region(0, 0, Put('x'), Put('P'), Put(EmptyKey), Put(NullKey), Put('q'));
        uint[] others = Region(-1, 0, Put('p'), Put('r'));
        uint[] first = Three("k"), apart = Two("n"), one = Regions(Region(0, 0, Put('a'), Put('b'), Put('c'))), two = Regions(Region(0, 0, Put('a'), Put('b')));
        return
        [
            Case(22300, Join(Unset(), pair, holed), Join(Settings(null), pair, holed), Join(Settings(null, near), pair, holed),
                Join(Settings(null, Over(["x"], ["y"])), pair, holed), Join(Settings(null, near), pair, two)),
            Case(22301, Join(Settings("w", near), marked, tagged), Join(Settings(null, near), marked, tagged),
                Join(Settings("w", near), marked, Regions(Region(0, 0, Put('a', "w"), Put('b')))),
                Join(Settings("w", near), marked, Regions(Region(0, 0, Put('a'), Put('b', "w"))))),
            Case(22302, Join(
                Settings(null, Over(["x"], ["t"]), Over(["t"], ["x"]), Over(["x"], ["y"]), Over(["S"], ["o"]), Over(["u"], ["o"]), Over(["s"], ["x", "u"])),
                Kinds(Row('a', "a", "a", "s"), Row('b', "b", "b", "o"), Row('c', "c", "c", "t"), Row('d', "d", "d", "u"), Untagged('e', "e", "e")),
                Regions(Region(0, 0, Put('a'), Put('b'), Put('c'), Put('e'))))),
            Case(22303, Join(Settings("w", near), twins, Regions(strays, others)), Join(Settings("w", near), twins, Regions(others, strays)),
                Join(Settings("w", near), twins, Regions(Region(0, 0, Put('q', "w"), Put('p'), Put('q'), Put('r'))))),
            Case(22304, Join(Settings(null, near), Kinds(
                    Both('a', "b", "u"), Both('b', "B", "v"), Both('c', "\ue000", "w"), Both('d', "\ud800\udc00", "x"),
                    Both('e', "\ud800", "\udc00"), Both('f', "", "z"), Both('g', "ba", "a")),
                Regions(Region(0, 0, Put('a'), Put('b'), Put('c'), Put('d'), Put('e'), Put('f'), Put('g'))))),
            Case(22305, Join(Settings(null, near), Kinds(
                    Both('a', "a", null), Both('b', "b", "m"), Both('c', "c", ""), Both('d', "d", "m "), Both('e', "e", " \t\r\n"),
                    Both('f', "f", "\u200b"), Both('g', "g", "\u0085\u00a0\u3000"), Untagged('h', "h", "")),
                Regions(Region(0, 0, Put('a'), Put('b'), Put('c'), Put('d'), Put('e'), Put('f'), Put('g'), Put('h'))))),
            Case(22306, Join(Settings(null, near, Over(["s"], ["t"])), Kinds(
                    Untagged('a', "a", "m"), Row('b', "b", "n", "s"), Row('c', "c", "m", "o"), Row('d', "d", "m", "s"),
                    Row('e', "e", "M", "o"), Row('f', "f", "k", "s"), Row('g', "g", "n", "t")),
                Regions(Region(0, 0, Put('a'), Put('b'), Put('c'), Put('d'), Put('e'), Put('g'))))),
            Case(22307, Join(Settings(null, near), first, one)),
            Case(22308, Join(Settings(null, near), first, one), Join(Settings(null, near), Three("z"), one)),
            Case(22309, Join(Settings(null, near), apart, two)),
            Case(22310, Join(Settings(null, near), apart, two), Join(Settings(null, near), Two("m"), two)),
        ];

        static uint[] Three(string mesh) => Kinds(Row('a', "a", mesh, "s"), Row('b', "b", "m", "o"), Row('c', "c", "k", "o"));
        static uint[] Two(string mesh) => Kinds(Row('a', "a", "m", "s"), Row('b', "b", mesh, "o"));
        static uint[] Both(int key, string id, string? mesh) => Row(key, id, mesh, "s", "o");
    }

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        var rows = new List<TileRow>();
        Scene[] scenes = Scenes(input);
        for (int i = 0; i < scenes.Length; i++)
        {
            TileRow[] result = Answer(scenes[i]);
            for (int row = 0; row < result.Length; row++) rows.Add(result[row]);
        }
        return rows.ToArray();
    }

    internal static Scene[] Scenes(in TileCommand input)
    {
        int at = 0;
        if (Next(input, ref at) != PlanOperation) throw new InvalidOperationException();
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++)
        {
            string? waiver = null;
            Rule[]? rules = null;
            if (Next(input, ref at) != 0)
            {
                waiver = ReadText(input, ref at);
                rules = new Rule[Next(input, ref at)];
                for (int rule = 0; rule < rules.Length; rule++) rules[rule] = new(ReadTags(input, ref at)!, ReadTags(input, ref at)!);
            }
            var kinds = new Kind[Next(input, ref at)];
            for (int kind = 0; kind < kinds.Length; kind++)
                kinds[kind] = new(Next(input, ref at), ReadText(input, ref at), ReadText(input, ref at), ReadTags(input, ref at));
            var regions = new Area[Next(input, ref at)];
            for (int region = 0; region < regions.Length; region++)
            {
                Key coord = Coord(input, ref at);
                var slots = new Slot[Next(input, ref at)];
                for (int slot = 0; slot < slots.Length; slot++)
                    slots[slot] = Next(input, ref at) == 0 ? default : new([Next(input, ref at)], ReadTags(input, ref at));
                regions[region] = new(coord, slots);
            }
            scenes[i] = new(waiver, rules, kinds, regions);
        }
        if (at * sizeof(uint) != input.Payload.Length) throw new InvalidOperationException();
        return scenes;
    }

    internal static string? ReadText(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        if (length == NoText) return null;
        var units = new char[length];
        for (int i = 0; i < units.Length; i++) units[i] = (char)Next(input, ref at);
        return new string(units);
    }

    internal static string[]? ReadTags(in TileCommand input, ref int at)
    {
        int length = Next(input, ref at);
        if (length == NoList) return null;
        var tags = new string[length];
        for (int i = 0; i < tags.Length; i++) tags[i] = ReadText(input, ref at)!;
        return tags;
    }

    private static TileRow[] Answer(Scene scene)
    {
        try
        {
            return Schedule(scene);
        }
        catch (Exception error)
        {
            return TileOutcomeRows.Failure(error);
        }
    }

    private static TileRow[] Schedule(Scene scene)
    {
        var rows = new List<TileRow>();
        if (scene.Rules is not { Length: > 0 } rules)
        {
            rows.Add(Count(1, 0));
            rows.Add(Count(5, 0));
            rows.Add(Count(7, 0));
            return rows.ToArray();
        }

        // Every candidate piece takes the archetype of its first object.
        var pieces = new Kind[scene.Kinds.Length];
        int found = 0;
        Placed[] placed = PlacedObjects(scene, pieces, ref found);
        var needsSamples = new bool[found];
        var needsSolid = new bool[found];
        var sides = new List<TileRow>();
        sides.Add(Count(7, rules.Length));
        for (int i = 0; i < rules.Length; i++)
        {
            bool subjectsExist = AnyKind(scene.Kinds, rules[i].Subjects);
            bool obstaclesExist = AnyKind(scene.Kinds, rules[i].Obstacles);
            sides.Add(new(8, TileFieldType.Bool, subjectsExist ? 0u : 1u));
            sides.Add(new(9, TileFieldType.Bool, obstaclesExist ? 0u : 1u));
            bool kept = subjectsExist && obstaclesExist;
            AddSide(sides, 10, placed, pieces, kept, rules[i].Subjects, needsSamples);
            AddSide(sides, 12, placed, pieces, kept, rules[i].Obstacles, needsSolid);
        }

        int[] order = Ordered(pieces, found, needsSamples, needsSolid);
        var meshes = new string[order.Length];
        var demands = new uint[order.Length];
        var ordinals = new int[order.Length];
        int count = 0;
        for (int i = 0; i < order.Length; i++)
        {
            string? mesh = pieces[order[i]].MeshRef;
            ordinals[i] = NoPiece;
            if (string.IsNullOrWhiteSpace(mesh)) continue;
            int ordinal = 0;
            while (ordinal < count && meshes[ordinal] != mesh) ordinal++;
            if (ordinal == count) meshes[count++] = mesh;
            demands[ordinal] |= (needsSamples[order[i]] ? 1u : 0u) | (needsSolid[order[i]] ? 2u : 0u);
            ordinals[i] = ordinal;
        }

        rows.Add(Count(1, count));
        for (int i = 0; i < count; i++)
        {
            rows.Add(Count(2, i));
            rows.Add(TileRow.String(3, TileFieldType.RawUtf16LE, meshes[i]));
            rows.Add(new(4, TileFieldType.U8, demands[i]));
        }
        rows.Add(Count(5, ordinals.Length));
        for (int i = 0; i < ordinals.Length; i++) rows.Add(new(6, TileFieldType.U32, (uint)ordinals[i], Present: ordinals[i] != NoPiece));
        TileRow[] listed = sides.ToArray();
        for (int i = 0; i < listed.Length; i++) rows.Add(listed[i]);
        return rows.ToArray();
    }

    internal static Placed[] PlacedObjects(Scene scene, Kind[] pieces, ref int found)
    {
        int slots = 0;
        for (int i = 0; i < scene.Regions.Length; i++) slots += scene.Regions[i].Slots.Length;
        var placed = new Placed[slots];
        int count = 0;
        long id = 0;
        for (int i = 0; i < scene.Regions.Length; i++)
        {
            Slot[] objects = scene.Regions[i].Slots;
            for (int slot = 0; slot < objects.Length; slot++)
            {
                id++;
                Slot o = objects[slot];
                int listed = Listed(scene.Kinds, o.Key);
                if (listed < 0) continue;
                if (scene.Waiver is not null && o.Tags is not null && Contains(o.Tags, scene.Waiver)) continue;
                int piece = 0;
                while (piece < found && pieces[piece].Id != scene.Kinds[listed].Id) piece++;
                if (piece == found) pieces[found++] = scene.Kinds[listed];
                placed[count++] = new(id, piece);
            }
        }
        var kept = new Placed[count];
        for (int i = 0; i < kept.Length; i++) kept[i] = placed[i];
        return kept;
    }

    private static int Listed(Kind[] kinds, int key)
    {
        if (key is EmptyKey or NullKey) return -1;
        for (int i = 0; i < kinds.Length; i++)
            if (kinds[i].Key == key) return i;
        return -1;
    }

    private static void AddSide(List<TileRow> rows, uint field, Placed[] placed, Kind[] pieces, bool kept, string[] wanted, bool[] needed)
    {
        var ids = new List<TileRow>();
        for (int i = 0; kept && i < placed.Length; i++)
        {
            if (!HasAnyTag(pieces[placed[i].Piece].Tags, wanted)) continue;
            ids.Add(new(field + 1, TileFieldType.I64, (ulong)placed[i].Id));
            needed[placed[i].Piece] = true;
        }
        TileRow[] listed = ids.ToArray();
        rows.Add(Count(field, listed.Length));
        for (int i = 0; i < listed.Length; i++) rows.Add(listed[i]);
    }

    internal static int[] Ordered(Kind[] pieces, int found, bool[] needsSamples, bool[] needsSolid)
    {
        int count = 0;
        for (int i = 0; i < found; i++)
            if (needsSamples[i] || needsSolid[i]) count++;
        var order = new int[count];
        int filled = 0;
        for (int i = 0; i < found; i++)
        {
            if (!needsSamples[i] && !needsSolid[i]) continue;
            int at = filled++;
            for (; at > 0 && string.CompareOrdinal(pieces[order[at - 1]].Id, pieces[i].Id) > 0; at--) order[at] = order[at - 1];
            order[at] = i;
        }
        return order;
    }

    internal static bool AnyKind(Kind[] kinds, string[] tags)
    {
        for (int i = 0; i < kinds.Length; i++)
            if (HasAnyTag(kinds[i].Tags, tags)) return true;
        return false;
    }

    internal static bool HasAnyTag(string?[]? tags, string[] wanted)
    {
        if (tags is null) return false;
        for (int i = 0; i < wanted.Length; i++)
            if (Contains(tags, wanted[i])) return true;
        return false;
    }

    private static bool Contains(string?[] tags, string wanted)
    {
        for (int i = 0; i < tags.Length; i++)
            if (tags[i] == wanted) return true;
        return false;
    }

    private static TileRow Count(uint id, int value) => new(id, TileFieldType.U32, (uint)value);

    internal static uint[] Text(string? text)
    {
        if (text is null) return [Word(NoText)];
        var words = new uint[text.Length + 1];
        words[0] = (uint)text.Length;
        for (int i = 0; i < text.Length; i++) words[i + 1] = text[i];
        return words;
    }

    internal static uint[] Tags(string?[]? tags)
    {
        if (tags is null) return [Word(NoList)];
        var words = new uint[tags.Length][];
        for (int i = 0; i < words.Length; i++) words[i] = Text(tags[i]);
        return MapOracle.Counted(words);
    }

    private static uint[] Unset() => [0];

    private static uint[] Settings(string? waiver) => Settings(waiver, new uint[0][]);

    private static uint[] Settings(string? waiver, params uint[][] rules) => Join([1], Text(waiver), MapOracle.Counted(rules));

    private static uint[] Over(string[] subjects, string[] obstacles) => Join(Tags(subjects), Tags(obstacles));

    private static uint[] Kinds(params uint[][] kinds) => MapOracle.Counted(kinds);

    private static uint[] Row(int key, string? id, string? mesh, params string?[] tags) => Join([Word(key)], Text(id), Text(mesh), Tags(tags));

    private static uint[] Untagged(int key, string? id, string? mesh) => Join([Word(key)], Text(id), Text(mesh), Tags(null));

    private static uint[] Regions(params uint[][] regions) => MapOracle.Counted(regions);

    private static uint[] Region(int rx, int rz, params uint[][] slots) => Join([Word(rx), Word(rz)], MapOracle.Counted(slots));

    private static uint[] Put(int key, params string?[] tags) => Join([1, Word(key)], Tags(tags));

    private static uint[] Put(int key) => Join([1, Word(key)], Tags(null));

    private static TileCommand Case(uint step, params uint[][] scenes) =>
        TileOracleInput.Clearance(step, Payload(PlanOperation, scenes, new uint[0]));
}
