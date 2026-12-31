using System;
using System.Buffers;

namespace KhaozEngine.Gui.Styles;

/// <summary>The form of a file path in a theme, the same on every system.</summary>
internal static class ThemePath
{
    private static readonly SearchValues<char> Allowed =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.");

    /// <summary>Whether the path is relative, with plain parts and forward slashes.</summary>
    internal static bool IsPlain(string path)
    {
        ReadOnlySpan<char> all = path;
        foreach (Range part in all.Split('/'))
            if (!IsPlainPart(all[part])) return false;
        return true;
    }

    private static bool IsPlainPart(ReadOnlySpan<char> part)
    {
        if (part.IsEmpty || part.ContainsAnyExcept(Allowed) || part[0] == '.' || part[^1] == '.') return false;
        int point = part.IndexOf('.');
        return !IsDevice(point < 0 ? part : part[..point]);
    }

    // Windows opens a device for these names in every folder and with every ending:
    // https://learn.microsoft.com/windows/win32/fileio/naming-a-file
    private static bool IsDevice(ReadOnlySpan<char> stem)
    {
        if (stem.Length == 4 && char.IsAsciiDigit(stem[3])) return Is(stem[..3], "COM") || Is(stem[..3], "LPT");
        return Is(stem, "CON") || Is(stem, "PRN") || Is(stem, "AUX") || Is(stem, "NUL");
    }

    private static bool Is(ReadOnlySpan<char> text, string name) => text.Equals(name, StringComparison.OrdinalIgnoreCase);
}
