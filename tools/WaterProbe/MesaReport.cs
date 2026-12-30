using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace KhaozEngine.WaterProbe;

/// <summary>What Mesa says about the processor after its own settings, from GALLIUM_DUMP_CPU.</summary>
internal static partial class MesaReport
{
    internal static bool IsPartOf(string line) => line.Contains("util_cpu_caps", StringComparison.Ordinal);

    internal static void Print(string log)
    {
        string[] values = Line().Matches(log).Select(match => $"{match.Groups[1].Value}={match.Groups[2].Value}")
            .Distinct().ToArray();
        Console.WriteLine(values.Length == 0
            ? "  Mesa printed nothing about the processor"
            : $"  Mesa uses {string.Join(' ', values)}");
    }

    [GeneratedRegex(@"util_cpu_caps[.>-]+(\w+)\s*=\s*(\w+)")]
    private static partial Regex Line();
}
