using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KhaozEngine.Tests.Gui;

/// <summary>Writes every different line of a record once and the cases as runs of their numbers.</summary>
internal sealed class RecordLines(string heading, string packedHeading)
{
    internal string Pack(string record)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var definitions = new StringBuilder(packedHeading).Append('\n');
        var cases = new StringBuilder("cases\n");
        int first = -1, last = -2;
        using var input = new StringReader(record);
        if (input.ReadLine() != heading) throw new InvalidDataException("Unknown record format.");
        while (input.ReadLine() is { } line)
        {
            if (line.StartsWith("case=", StringComparison.Ordinal))
            {
                EndRun();
                cases.Append(line).Append('\n');
                continue;
            }
            if (!numbers.TryGetValue(line, out int number))
            {
                numbers.Add(line, number = numbers.Count);
                definitions.Append(line).Append('\n');
            }
            if (number != last + 1)
            {
                EndRun();
                first = number;
            }
            last = number;
        }
        EndRun();
        return definitions.Append(cases).ToString();

        void EndRun()
        {
            if (first >= 0) cases.Append(CultureInfo.InvariantCulture, $"{first}").Append(first == last ? "" : FormattableString.Invariant($"-{last}")).Append('\n');
            (first, last) = (-1, -2);
        }
    }

    internal string Expand(string packed)
    {
        using var input = new StringReader(packed);
        if (input.ReadLine() != packedHeading) throw new InvalidDataException("Unknown dictionary format.");
        var definitions = new List<string>();
        while (input.ReadLine() is { } definition && definition != "cases") definitions.Add(definition);
        var record = new StringBuilder(heading).Append('\n');
        while (input.ReadLine() is { } line)
        {
            if (line.StartsWith("case=", StringComparison.Ordinal))
            {
                record.Append(line).Append('\n');
                continue;
            }
            string[] ends = line.Split('-');
            int last = int.Parse(ends[^1], CultureInfo.InvariantCulture);
            for (int number = int.Parse(ends[0], CultureInfo.InvariantCulture); number <= last; number++)
                record.Append(definitions[number]).Append('\n');
        }
        return record.ToString();
    }
}
