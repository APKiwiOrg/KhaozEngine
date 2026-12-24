using System;
using System.Globalization;
using System.Text;

namespace KhaozEngine.Game;

/// <summary>Breaks a text into lines for the box that SDL draws itself on X11, which gets as wide as the longest line.</summary>
internal static class MessageLines
{
    internal const int Columns = 80;

    /// <summary>Breaks at spaces and between Chinese or Japanese characters. The breaks of the text stay, and so does a longer word.</summary>
    internal static string Wrap(string text)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++) lines[i] = WrapLine(lines[i].TrimEnd(' '));
        return string.Join('\n', lines);
    }

    static string WrapLine(string line)
    {
        var wrapped = new StringBuilder(line.Length + 8);
        int column = 0;
        for (int start = 0; start < line.Length;)
        {
            int word = start;
            while (line[word] == ' ') word++;
            int end = EndOfWord(line, word, out int width);
            if (column > 0 && column + (word - start) + width > Columns)
            {
                wrapped.Append('\n');
                (start, column) = (word, 0);
            }
            wrapped.Append(line, start, end - start);
            column += word - start + width;
            start = end;
        }
        return wrapped.ToString();
    }

    static int EndOfWord(string line, int start, out int width)
    {
        width = 0;
        int end = start;
        for (Rune previous = default; end < line.Length && line[end] != ' ';)
        {
            Rune.DecodeFromUtf16(line.AsSpan(end), out Rune next, out _);
            if (end > start && BreaksBetween(previous, next)) break;
            // A Chinese, Japanese or Korean character takes the room of two Latin ones.
            width += IsWide(next) ? 2 : 1;
            end += StringInfo.GetNextTextElementLength(line, end);
            previous = next;
        }
        return end;
    }

    static bool BreaksBetween(Rune previous, Rune next)
        => (StandsWithoutSpaces(previous) || StandsWithoutSpaces(next))
            && Rune.GetUnicodeCategory(previous) is not (UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation)
            && Rune.GetUnicodeCategory(next) is not (UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation
                or UnicodeCategory.OtherPunctuation or UnicodeCategory.ModifierLetter);

    // Korean puts spaces between its words. Thai, Lao and Khmer do not, but a break inside a phrase needs a dictionary.
    static bool StandsWithoutSpaces(Rune character)
        => IsWide(character) && character.Value is not (<= 0x115F or >= 0x3130 and <= 0x318F or >= 0xAC00 and <= 0xD7A3);

    static bool IsWide(Rune character) => character.Value is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF
        or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE6F or >= 0xFF01 and <= 0xFF60
        or >= 0xFFE0 and <= 0xFFE6 or >= 0x20000 and <= 0x3FFFF;
}
