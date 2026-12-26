using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Writes the rows of a channel step as text for compare-tile-rows.py, one table for each kind of row.</summary>
internal static class TileChannelTables
{
    /// <summary>The folder that KETT_ROWS names, or null when nobody asked for rows.</summary>
    internal static string? Folder => Environment.GetEnvironmentVariable("KETT_ROWS") is { Length: > 0 } folder ? folder : null;

    /// <summary>One table, whose places are the leading numbers of each row, with the answer first.</summary>
    internal static void Write(string folder, uint step, string name, string[] columns, IEnumerable<(int[] Place, TileRow[] Row)> rows)
    {
        using var file = new StreamWriter(Path.Combine(folder, $"{step}-{name}.managed.tsv")) { NewLine = "\n" };
        file.WriteLine(string.Join('\t', columns));
        foreach (var (place, row) in rows) file.WriteLine(string.Join('\t', place.Select(number => Text(number)).Concat(row.Select(Spelled))));
    }

    private static string Spelled(TileRow field) => field.Type switch
    {
        TileFieldType.F32 => $"0x{field.Bits:x8}",
        TileFieldType.I16 => Text((short)field.Bits),
        TileFieldType.I32 => Text((int)field.Bits),
        TileFieldType.RawUtf16LE => field.Text is { } text ? $"\"{string.Concat(text.Select(Unit))}\"" : "absent",
        _ => Text((long)field.Bits),
    };

    private static string Unit(char unit) => unit is >= ' ' and <= '~' and not '"' and not '\\' ? unit.ToString() : $"\\u{(int)unit:x4}";

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
