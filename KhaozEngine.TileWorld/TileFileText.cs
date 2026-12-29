using System;
using System.Collections.Generic;
using System.Text;

namespace KhaozEngine.TileWorld;

internal static class TileFileText
{
    internal static string Spelling(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }
            return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        }
        return text;
    }

    internal static bool Same(string? first, string? second) =>
        first == second || (first is not null && second is not null && Spelling(first) == Spelling(second));

    internal static bool SameSequence(IReadOnlyList<string> first, IReadOnlyList<string> second)
    {
        if (ReferenceEquals(first, second)) return true;
        if (first.Count != second.Count) return false;
        for (int i = 0; i < first.Count; i++)
            if (!Same(first[i], second[i])) return false;
        return true;
    }
}
