using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KhaozEngine.WaterProbe;

/// <summary>The one draw, outside the engine.</summary>
internal static class DrawProgram
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(170);

    internal static Answer Ask(string program, string data, string folder, bool full, IReadOnlyDictionary<string, string?> mesa)
    {
        string[] arguments = full ? [data, folder, "full"] : [data, folder];
        var process = ProbeProcess.Run(program, arguments, Path.Combine(folder, "draw.log"), Limit, mesa);
        Console.WriteLine($"  {process.Time.TotalSeconds:F0} s, {process.Ending}");
        MesaReport.Print(process.Log);
        string[] lines = process.Log.Split('\n', StringSplitOptions.TrimEntries);
        foreach (string line in process.Log.Split('\n').Where(line => !MesaReport.IsPartOf(line)))
            Console.WriteLine($"  {line.TrimEnd()}");
        string? result = lines.LastOrDefault(line => line.StartsWith("RESULT ", StringComparison.Ordinal));
        if (result is null || process.ExitCode != 0) return new(null, "no result");
        return new(result.StartsWith("RESULT measured=right", StringComparison.Ordinal), result["RESULT ".Length..]);
    }
}
