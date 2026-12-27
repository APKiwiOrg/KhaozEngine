using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Seeded JSON documents and damages, made the same way by the C++ traces.</summary>
internal sealed class Dice(uint state)
{
    private uint _state = state;

    internal static uint Next(uint seed)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        return seed ^ (seed << 5);
    }

    internal uint Roll() => _state = Next(_state);
    internal int Below(int count) => (int)(Roll() % (uint)count);
    internal string Pick(string[] pool) => pool[Below(pool.Length)];

    internal void Shuffle<T>(IList<T> values)
    {
        for (int i = values.Count; i > 1; --i)
        {
            int other = Below(i);
            (values[i - 1], values[other]) = (values[other], values[i - 1]);
        }
    }
}

internal sealed class JsonTree
{
    private JsonTree(char shape, byte[] token, List<(byte[] Name, JsonTree Value)> items) =>
        (Shape, Token, Items) = (shape, token, items);

    internal char Shape { get; }
    internal byte[] Token { get; }
    internal List<(byte[] Name, JsonTree Value)> Items { get; }

    internal static JsonTree Raw(string token) => new('v', Encoding.UTF8.GetBytes(token), []);
    internal static JsonTree Text(string content) => Raw("\"" + content + "\"");
    internal static JsonTree Number(long value) => Raw(value.ToString(CultureInfo.InvariantCulture));
    internal static JsonTree Object(params (string Name, JsonTree Value)[] members) =>
        new('{', [], members.Select(m => (Encoding.UTF8.GetBytes("\"" + m.Name + "\""), m.Value)).ToList());
    internal static JsonTree Array(IEnumerable<JsonTree> items) =>
        new('[', [], items.Select(item => (System.Array.Empty<byte>(), item)).ToList());

    internal JsonTree Copy() => new(Shape, Token, Items.Select(item => (item.Name, item.Value.Copy())).ToList());

    internal byte[] Serialize()
    {
        var result = new MemoryStream();
        Append(result);
        return result.ToArray();
    }

    private void Append(MemoryStream result)
    {
        if (Shape == 'v')
        {
            result.Write(Token);
            return;
        }
        result.WriteByte((byte)Shape);
        for (int i = 0; i < Items.Count; ++i)
        {
            if (i != 0) result.WriteByte((byte)',');
            if (Shape == '{')
            {
                result.Write(Items[i].Name);
                result.WriteByte((byte)':');
            }
            Items[i].Value.Append(result);
        }
        result.WriteByte((byte)(Shape == '{' ? '}' : ']'));
    }
}

internal static class MapJsonDamage
{
    private static readonly string[] Traps =
    [
        "null", "[]", "{}", "\"\"", "\" \"", @"""\ud800""", @"""x\udc00""", @"""\u2003""", "1.0", "1e2", "-0",
        "-1", "255", "256", "65536", "2147483648", "true", "\"0\"", "\"+1\"", "\"01\"", "\"-0\"", "\"nope\"",
        "\"\u200b\"", "\"" + new string('q', 200) + "\"", "\"" + new string('\u00e9', 99) + "\"", @"""\u0000""",
        @"""\u001f""", "[0]", "[null]", "{\"a\":1}", "3", "5", "0", "\"9223372036854775808\"", " 1 ", "65",
    ];

    private static readonly byte[][] WrongNames = new[]
    {
        "\"zz\"", "\"a.b\"", @"""a\u2028""", "\"\"", "\"" + new string('k', 193) + "\"", "\"Type\"",
        @"""\u0069d""", @"""typ\u0065""", @"""\ud800""", @"""bad\ud800""", @"""typ\ud800""", @"""id\udc00""",
    }.Select(Encoding.UTF8.GetBytes).Append([(byte)'"', (byte)'b', 0xff, (byte)'"']).ToArray();

    internal static void Member(JsonTree root, Dice roll, string focus)
    {
        var found = new List<JsonTree>();
        if (roll.Below(2) == 0)
        {
            byte[] wanted = Encoding.UTF8.GetBytes("\"" + focus + "\"");
            foreach (var (name, value) in root.Items)
                if (name.AsSpan().SequenceEqual(wanted)) Collect(value, found);
        }
        if (found.Count == 0) Collect(root, found);
        if (found.Count == 0) return;
        JsonTree target = found[roll.Below(found.Count)];
        if (target.Shape == '{') DamageObject(target, roll);
        else DamageArray(target, roll);
    }

    internal static byte[] Bytes(byte[] source, Dice roll, int kind)
    {
        var bytes = source.ToList();
        if (bytes.Count == 0) return source;
        int at = roll.Below(bytes.Count);
        switch (kind)
        {
            case 0:
                bytes[at] ^= (byte)(roll.Below(255) + 1);
                break;
            case 1:
                bytes.RemoveRange(at, Math.Min(roll.Below(15) + 1, bytes.Count - at));
                break;
            case 2:
                byte moved = bytes[at];
                int to = roll.Below(bytes.Count);
                bytes.RemoveAt(at);
                bytes.Insert(to, moved);
                break;
            case 3:
                var piece = bytes.GetRange(at, Math.Min(roll.Below(40) + 1, bytes.Count - at));
                bytes.InsertRange(roll.Below(bytes.Count), piece);
                break;
            default:
                bytes.RemoveRange(at, bytes.Count - at);
                break;
        }
        return bytes.ToArray();
    }

    private static void Collect(JsonTree node, List<JsonTree> found)
    {
        if (node.Shape == '{' || (node.Shape == '[' && node.Items.Count != 0)) found.Add(node);
        foreach (var (_, value) in node.Items) Collect(value, found);
    }

    private static JsonTree Trap(Dice roll) => JsonTree.Raw(Traps[roll.Below(Traps.Length)]);

    private static void AddMember(JsonTree target, Dice roll)
    {
        byte[] name = WrongNames[roll.Below(WrongNames.Length)];
        JsonTree value = Trap(roll);
        target.Items.Insert(roll.Below(target.Items.Count + 1), (name, value));
    }

    private static void DamageObject(JsonTree target, Dice roll)
    {
        if (target.Items.Count == 0)
        {
            AddMember(target, roll);
            return;
        }
        int at = roll.Below(target.Items.Count);
        switch (roll.Below(6))
        {
            case 0:
                int chosen = roll.Below(Traps.Length + 1);
                var copy = (target.Items[at].Name,
                    chosen == Traps.Length ? target.Items[at].Value.Copy() : JsonTree.Raw(Traps[chosen]));
                target.Items.Insert(roll.Below(target.Items.Count + 1), copy);
                break;
            case 1:
                AddMember(target, roll);
                break;
            case 2:
                target.Items.RemoveAt(at);
                break;
            case 3:
                target.Items[at] = (WrongNames[roll.Below(WrongNames.Length)], target.Items[at].Value);
                break;
            case 4:
                int other = roll.Below(target.Items.Count);
                (target.Items[at], target.Items[other]) = (target.Items[other], target.Items[at]);
                break;
            default:
                target.Items[at] = (target.Items[at].Name, Trap(roll));
                break;
        }
    }

    private static void DamageArray(JsonTree target, Dice roll)
    {
        int at = roll.Below(target.Items.Count);
        switch (roll.Below(4))
        {
            case 0:
                target.Items.Insert(at, (target.Items[at].Name, target.Items[at].Value.Copy()));
                break;
            case 1:
                target.Items.RemoveAt(at);
                break;
            case 2:
                target.Items[at] = (target.Items[at].Name, Trap(roll));
                break;
            default:
                int other = roll.Below(target.Items.Count);
                (target.Items[at], target.Items[other]) = (target.Items[other], target.Items[at]);
                break;
        }
    }
}
