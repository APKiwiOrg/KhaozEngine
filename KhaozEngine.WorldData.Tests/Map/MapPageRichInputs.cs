using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Directory and index pages of varied shape.</summary>
internal static class MapPageRichInputs
{
    internal sealed record PageCase(string Surface, MapSlotRect Covers, int Entries, byte[] Bytes);

    private static readonly string[] Surfaces = ["s", "s1", "a.b", "\u00e9", "\uE000", "\U00010000"];
    private static readonly string[] Names = ["a", "b", "ab", "A", "\u00e9", "\uE000", "\U00010000", "c d"];

    internal static PageCase Page(uint seed, bool directory, bool damaged)
    {
        var roll = new Dice(seed);
        var (surface, covers, entries, root) = directory ? Directory(roll) : Index(roll);
        var later = new List<int>();
        if (damaged)
        {
            int count = 1 + roll.Below(3);
            for (int i = 0; i < count; ++i)
            {
                if (roll.Below(2) == 0) MapJsonDamage.Member(root, roll, directory ? "pages" : "entries");
                else later.Add(roll.Below(5));
            }
        }
        byte[] bytes = root.Serialize();
        foreach (int kind in later) bytes = MapJsonDamage.Bytes(bytes, roll, kind);
        return new(surface, covers, entries, bytes);
    }

    private static string Digest(Dice roll)
    {
        char[] result = new char[64];
        for (int i = 0; i < result.Length; ++i) result[i] = "0123456789abcdef"[roll.Below(16)];
        return new(result);
    }

    private static JsonTree Decimal(long value) => JsonTree.Text(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>An object whose members keep their order three times in four.</summary>
    private static JsonTree Shuffled(Dice roll, params (string, JsonTree)[] members)
    {
        if (roll.Below(4) == 0) roll.Shuffle(members);
        return JsonTree.Object(members);
    }

    private static JsonTree Rect(Dice roll, MapSlotRect value) => Shuffled(roll,
        ("minX", JsonTree.Number(value.MinX)), ("minZ", JsonTree.Number(value.MinZ)),
        ("maxXExclusive", JsonTree.Number(value.MaxXExclusive)), ("maxZExclusive", JsonTree.Number(value.MaxZExclusive)));

    private static List<string> SomeNames(Dice roll, int most)
    {
        var pool = Names.ToList();
        roll.Shuffle(pool);
        int count = roll.Below(most + 1);
        pool.RemoveRange(count, pool.Count - count);
        return pool;
    }

    private static JsonTree Texts(List<string> values) => JsonTree.Array(values.Select(JsonTree.Text).ToArray());

    private static JsonTree Key(Dice roll, string surface, long x, long z) =>
        Shuffled(roll, ("surfaceId", JsonTree.Text(surface)), ("slotX", Decimal(x)), ("slotZ", Decimal(z)));

    private static (string, MapSlotRect, int, JsonTree) Directory(Dice roll)
    {
        string surface = roll.Pick(Surfaces);
        int corner = roll.Below(8);
        long x = corner == 0 ? long.MinValue : corner == 1 ? long.MaxValue - 8 : roll.Below(9) - 4;
        long z = roll.Below(9) - 4;
        var covers = new MapSlotRect(x, z, x + 8, z + 8);
        var spots = Enumerable.Range(0, 16).ToList();
        roll.Shuffle(spots);
        int count = 1 + Math.Min(roll.Below(8), roll.Below(8));
        var pages = new List<JsonTree>();
        foreach (int spot in spots.Take(count))
        {
            long minX = x + spot % 4 * 2;
            long minZ = z + spot / 4 * 2;
            long maxX = minX + 1 + roll.Below(2);
            long maxZ = minZ + 1 + roll.Below(2);
            JsonTree box = Rect(roll, new(minX, minZ, maxX, maxZ));
            string sha = Digest(roll);
            int entries = 1 + roll.Below(256);
            pages.Add(Shuffled(roll, ("covers", box), ("sha256", JsonTree.Text(sha)), ("entryCount", JsonTree.Number(entries))));
        }
        return (surface, covers, pages.Count, JsonTree.Object(("surfaceId", JsonTree.Text(surface)),
            ("covers", Rect(roll, covers)), ("pages", JsonTree.Array(pages))));
    }

    private static JsonTree Cells(Dice roll, long slotX, long slotZ)
    {
        long firstX = roll.Below(64);
        long firstZ = roll.Below(64);
        long width = 1 + roll.Below((int)(64 - firstX));
        long depth = 1 + roll.Below((int)(64 - firstZ));
        long minX = slotX * 64 + firstX;
        long minZ = slotZ * 64 + firstZ;
        return Rect(roll, new(minX, minZ, minX + width, minZ + depth));
    }

    private static JsonTree Entry(Dice roll, string surface, long x, long z)
    {
        bool extreme = roll.Below(8) == 0;
        int low = extreme ? int.MinValue : roll.Below(1000) - 500;
        int high = extreme ? int.MaxValue : low + roll.Below(100);
        JsonTree own = Key(roll, surface, x, z);
        JsonTree box = Cells(roll, x, z);
        string payload = Digest(roll);
        string semantic = Digest(roll);
        var dependencies = new List<JsonTree>();
        int dependencyCount = roll.Below(4);
        for (int i = 0; i < dependencyCount; ++i)
        {
            string other = roll.Pick(Surfaces);
            long slotZ = roll.Below(3) - 1;
            dependencies.Add(Key(roll, other, i, slotZ));
        }
        var records = SomeNames(roll, 4);
        var incidents = new List<JsonTree>();
        foreach (string id in SomeNames(roll, 3))
        {
            string other = roll.Pick(Surfaces);
            long slotX = roll.Below(3) - 1;
            long slotZ = roll.Below(3) - 1;
            JsonTree anchor = Key(roll, other, slotX, slotZ);
            incidents.Add(Shuffled(roll, ("id", JsonTree.Text(id)), ("anchor", anchor)));
        }
        var spaces = SomeNames(roll, 4);
        return Shuffled(roll, ("key", own), ("cells", box), ("minHeightUnits", JsonTree.Number(low)),
            ("maxHeightUnits", JsonTree.Number(high)), ("payloadSha256", JsonTree.Text(payload)),
            ("semanticSha256", JsonTree.Text(semantic)), ("dependencies", JsonTree.Array(dependencies)),
            ("recordIds", Texts(records)), ("incidentRecords", JsonTree.Array(incidents)), ("spaceIds", Texts(spaces)));
    }

    private static (string, MapSlotRect, int, JsonTree) Index(Dice roll)
    {
        string surface = roll.Pick(Surfaces);
        long x = roll.Below(9) - 4;
        long z = roll.Below(9) - 4;
        int width = 1 + roll.Below(4);
        int depth = 1 + roll.Below(4);
        var covers = new MapSlotRect(x, z, x + width, z + depth);
        // Slot keys in Z then X order, as a page stores them.
        var spots = Enumerable.Range(0, width * depth).ToList();
        roll.Shuffle(spots);
        int maxEntries = Math.Min(5, spots.Count);
        int count = 1 + Math.Min(roll.Below(maxEntries), roll.Below(maxEntries));
        var entries = new List<JsonTree>();
        foreach (int spot in spots.Take(count).Order())
            entries.Add(Entry(roll, surface, x + spot % width, z + spot / width));
        return (surface, covers, entries.Count, JsonTree.Object(("surfaceId", JsonTree.Text(surface)),
            ("covers", Rect(roll, covers)), ("entries", JsonTree.Array(entries))));
    }
}
