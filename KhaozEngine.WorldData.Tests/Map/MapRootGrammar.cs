using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Generates the trace's roots from root-grammar.txt, byte for byte as map_root_grammar.cpp does.</summary>
internal sealed class MapRootGrammar
{
    enum Join { Sequence, List, Object }
    enum PartKind { Text, Rule, List, Object }

    readonly record struct Part(PartKind Kind, string Text, string[]? Members = null);

    sealed class Node
    {
        internal Join Join;
        internal readonly List<object> Parts = [];
        internal List<(int Op, string Junk)>? Damage;

        internal void AddDamage(int op, string junk) => (Damage ??= []).Add((op, junk));
    }

    readonly Dictionary<string, List<Part[]>> _rules = new(StringComparer.Ordinal);
    readonly List<Node> _nodes = [];
    uint _state;

    internal MapRootGrammar(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int split = line.IndexOf(" =", StringComparison.Ordinal);
            string name = line[..split];
            if (!_rules.TryGetValue(name, out List<Part[]>? alternatives)) _rules.Add(name, alternatives = []);
            alternatives.Add(Parse(line.Length > split + 3 ? line[(split + 3)..] : ""));
        }
    }

    internal static MapRootGrammar Load() => new(File.ReadLines(MapPageTrace.Fixture("root-grammar.txt")));

    const string Alphabet = "{}[],:\"0-e.xnt \\/*";
    const int NodeOps = 6;
    const int ByteOps = 7;

    /// <summary>The bytes of one case and the name of what was done to them.</summary>
    internal (byte[] Bytes, string Group) Case(uint index, string form, bool damaged)
    {
        _state = 0x924fd613u ^ unchecked(index * 0x9e3779b9u);
        if (_state == 0) _state = 1;
        _nodes.Clear();
        Node root = Expand(form);
        var bytes = new List<(int Op, uint At, uint With)>();
        string group = "valid";
        if (damaged)
        {
            int count = 1 + (int)(Next() % 3);
            for (int i = 0; i < count; i++)
            {
                int op = (int)(Next() % (NodeOps + ByteOps));
                if (i == 0) group = "op" + op.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (op < NodeOps)
                {
                    Node target = _nodes[(int)(Next() % (uint)_nodes.Count)];
                    string junk = op == 2 ? Render(Expand("junk")) : "";
                    target.AddDamage(op, junk);
                }
                else
                {
                    uint at = Next();
                    bytes.Add((op, at, Next()));
                }
            }
        }
        else if (Next() % 4 == 0)
        {
            _nodes[(int)(Next() % (uint)_nodes.Count)].AddDamage(3, "");
        }

        byte[] text = Encoding.UTF8.GetBytes(Render(root));
        if (!damaged && Next() % 4 == 0) text = CommentAfterComma(text, Next());
        foreach ((int op, uint at, uint with) in bytes) text = DamageBytes(text, op, at, with);
        return (text, group);
    }

    uint Next()
    {
        _state ^= _state << 13;
        _state ^= _state >> 17;
        _state ^= _state << 5;
        return _state;
    }

    static Part[] Parse(string text)
    {
        var parts = new List<Part>();
        int from = 0;
        while (from < text.Length)
        {
            int open = text.IndexOf('<', from);
            if (open < 0) open = text.Length;
            if (open > from) parts.Add(new(PartKind.Text, text[from..open]));
            if (open == text.Length) break;
            int close = text.IndexOf('>', open);
            string inner = text[(open + 1)..close];
            from = close + 1;
            if (inner[0] == '{') parts.Add(new(PartKind.Object, "", inner[1..^1].Split(' ')));
            else if (inner[^1] == '*') parts.Add(new(PartKind.List, inner[..^1]));
            else parts.Add(new(PartKind.Rule, inner));
        }
        return parts.ToArray();
    }

    Node Expand(string rule)
    {
        List<Part[]> alternatives = _rules[rule];
        Part[] parts = alternatives[(int)(Next() % (uint)alternatives.Count)];
        var node = new Node();
        _nodes.Add(node);
        foreach (Part part in parts)
            node.Parts.Add(part.Kind switch
            {
                PartKind.Object => Members(part.Members!),
                PartKind.List => Repeated(part.Text),
                PartKind.Rule => Expand(part.Text),
                _ => part.Text,
            });
        return node;
    }

    Node Repeated(string rule)
    {
        var list = new Node { Join = Join.List };
        int count = (int)(Next() % 4);
        for (int i = 0; i < count; i++) list.Parts.Add(Expand(rule));
        return list;
    }

    Node Members(string[] names)
    {
        var members = new Node { Join = Join.Object };
        foreach (string name in names) members.Parts.Add(Expand(name));
        if (Next() % 2 == 0)
            for (int i = members.Parts.Count - 1; i > 0; i--)
            {
                int j = (int)(Next() % (uint)(i + 1));
                (members.Parts[i], members.Parts[j]) = (members.Parts[j], members.Parts[i]);
            }
        return members;
    }

    static string Render(Node node)
    {
        var text = new StringBuilder();
        Render(node, text);
        return text.ToString();
    }

    static void Render(Node node, StringBuilder text)
    {
        int start = text.Length;
        if (node.Join == Join.Object) text.Append('{');
        bool first = true;
        foreach (object part in node.Parts)
        {
            int before = text.Length;
            if (!first && node.Join != Join.Sequence) text.Append(',');
            int content = text.Length;
            if (part is string literal) text.Append(literal);
            else Render((Node)part, text);
            if (text.Length == content) text.Length = before;
            else first = false;
        }
        if (node.Join == Join.Object) text.Append('}');
        if (node.Damage is not { } damage) return;
        string changed = text.ToString(start, text.Length - start);
        foreach ((int op, string junk) in damage) changed = Damaged(changed, op, junk);
        text.Length = start;
        text.Append(changed);
    }

    static string Damaged(string text, int op, string junk)
    {
        switch (op)
        {
            case 0: return "";
            case 1: return text + "," + text;
            case 2:
                int colon = text.IndexOf("\":", StringComparison.Ordinal);
                return text.Length != 0 && text[0] == '"' && colon >= 0 ? text[..(colon + 2)] + junk : junk;
            case 3: return Recased(text);
            case 4: return Escaped(text);
            default: return text + "," + Recased(text);
        }
    }

    // The first quoted piece is the name of a member in most nodes.
    static (int Start, int End) Quoted(string text)
    {
        int start = text.IndexOf('"');
        int end = start < 0 ? -1 : text.IndexOf('"', start + 1);
        return end < 0 ? (0, 0) : (start + 1, end);
    }

    // A piece with an escape stays, since no JSON writes its letter large.
    static string Recased(string text)
    {
        (int start, int end) = Quoted(text);
        if (text.AsSpan(start, end - start).Contains('\\')) return text;
        char[] result = text.ToCharArray();
        for (int i = start; i < end; i++)
            if (result[i] is >= 'a' and <= 'z') result[i] = (char)(result[i] - 32);
        return new string(result);
    }

    static string Escaped(string text)
    {
        (int start, int end) = Quoted(text);
        if (start >= end || !char.IsAsciiLetter(text[start])) return text;
        return string.Concat(text.AsSpan(0, start),
            "\\u00" + ((int)text[start]).ToString("x2", System.Globalization.CultureInfo.InvariantCulture),
            text.AsSpan(start + 1));
    }

    static byte[] CommentAfterComma(byte[] text, uint pick)
    {
        int commas = text.Count(value => value == (byte)',');
        if (commas == 0) return text;
        int wanted = (int)(pick % (uint)commas);
        for (int i = 0; i < text.Length; i++)
            if (text[i] == (byte)',' && wanted-- == 0) return Spliced(text, i + 1, 0, "/*c*/"u8);
        return text;
    }

    static byte[] Spliced(byte[] text, int at, int removed, ReadOnlySpan<byte> added) =>
        [.. text.AsSpan(0, at), .. added, .. text.AsSpan(at + removed)];

    static byte[] DamageBytes(byte[] text, int op, uint pick, uint with)
    {
        if (text.Length == 0) return text;
        int at = (int)(pick % (uint)text.Length);
        byte letter = (byte)Alphabet[(int)(with % (uint)Alphabet.Length)];
        return op switch
        {
            6 => Spliced(text, at, 1, []),
            7 => Spliced(text, at, 1, [letter]),
            8 => Spliced(text, at, 0, [letter]),
            9 => text[..at],
            10 => Spliced(text, at, 0, [0xc0, 0xaf]),
            11 => Spliced(text, at, 0, "\\ud800"u8),
            _ => Spliced(text, at, 0, "/*c*/"u8),
        };
    }
}
