using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Tests.WorldData.MapReading;

internal static class Program
{
    const string Prefix = "KE_MAP_WINDOW_ORACLE_";
    // A sweep of 272 maps of crossed floors has to compare 4000 windows, and a shorter one its share of them.
    const int FullCrossedMaps = 272, FullCrossedWindows = 4000;
    static readonly Regex GroupLine = new(@"finding group (?<name>.+) windows=(?<windows>\d+) seeds=(?<seeds>\d+) (?<verdict>accepted|red)");
    static readonly List<(string Phase, string Name, string Verdict, int Windows, int Seeds)> Groups = [];

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length > 3)
                throw new ArgumentException("Usage: MapWindowOracleHosted [total-seeds [seeds-per-job [crossed-maps]]]");
            int total = args.Length > 0 ? PositiveInteger(args[0]) : 200;
            int batch = args.Length > 1 ? PositiveInteger(args[1]) : total;
            int crossed = args.Length > 2 ? PositiveInteger(args[2]) : 0;
            int repeat = PositiveInteger(Environment.GetEnvironmentVariable("TIMING_REPEAT") ?? "1");
            int first = checked((repeat - 1) * batch);
            if (first >= total)
                throw new ArgumentException($"Hosted repeat {repeat} starts beyond the {total} requested seeds.");
            return Replay(first, Math.Min(batch, total - first), crossed, repeat, (total - 1) / batch + 1);
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure.Message);
            return 1;
        }
    }

    static int PositiveInteger(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
            ? number : throw new ArgumentException($"Expected a positive integer, received '{value}'.");

    static int Replay(int first, int count, int crossed, int repeat, int jobs)
    {
        string native = Environment.GetEnvironmentVariable("TIMING_NATIVE")
            ?? throw new InvalidOperationException("TIMING_NATIVE must name the directory with the native oracle.");
        string program = Path.GetFullPath(Path.Combine(native,
            OperatingSystem.IsWindows() ? "khaoz_native_map_seed_tests.exe" : "khaoz_native_map_seed_tests"));
        var total = Stopwatch.StartNew();
        var scratch = Directory.CreateTempSubdirectory("khaoz-window-oracle-");
        try
        {
            Console.WriteLine($"Family and mixed seeds {first} through {first + count - 1}");
            bool families = Run(program, "map_window_oracle_seeds", first, count);
            if (!Run(program, "map_window_oracle_mixed", first, count, export: scratch.FullName))
                return 1;

            string receipt = Path.Combine(scratch.FullName, "accepted.txt");
            bool accepted = ValidateMixes(scratch.FullName, receipt, first, count);
            bool mixed = Run(program, "map_window_oracle_mixed", first, count, receipt: receipt);
            bool dedicated = crossed == 0 || RunCrossed(program, crossed, repeat, jobs);
            Console.WriteLine(FormattableString.Invariant($"Replay time {total.Elapsed.TotalSeconds:F2} seconds"));
            return PrintGroups(crossed == 0 ? 2 : 3) && families && accepted && mixed && dedicated ? 0 : 1;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    static bool PrintGroups(int phases)
    {
        foreach (var group in Groups.GroupBy(row => (row.Name, row.Verdict)))
            Console.WriteLine($"{group.Key.Verdict,-8} {group.Key.Name}: windows={group.Sum(row => row.Windows)} seeds={group.Sum(row => row.Seeds)} ("
                + string.Join(", ", group.Select(row => $"{row.Phase} {row.Windows}/{row.Seeds}")) + ")");
        int reported = Groups.Select(row => row.Phase).Distinct().Count();
        if (reported == phases)
            return Groups.TrueForAll(row => row.Verdict == "accepted" || row.Windows == 0);
        Console.WriteLine($"Only {reported} of {phases} comparisons reported their groups");
        return false;
    }

    static bool RunCrossed(string program, int maps, int repeat, int jobs)
    {
        if (maps < jobs)
            throw new ArgumentException("The crossed-floor sweep needs at least one map per job.");
        int Divide(int total, int part) => (int)((long)total * part / jobs);
        int first = Divide(maps, repeat - 1);
        int count = Divide(maps, repeat) - first;
        int windows = (int)((long)FullCrossedWindows * maps / FullCrossedMaps);
        int minimum = Divide(windows, repeat) - Divide(windows, repeat - 1);
        Console.WriteLine($"Crossed-floor samples {first} through {first + count - 1}, minimum {minimum} compared windows");
        return Run(program, "map_window_oracle_seeds", first, count, kind: "crossed-floors", minimumCompared: minimum);
    }

    static bool ValidateMixes(string folder, string receipt, int first, int count)
    {
        var expected = Enumerable.Range(first, count).Select(seed =>
            FormattableString.Invariant($"seed-mix-{seed}.json")).Append("seed-mix-distant-paint.json")
            .ToHashSet(StringComparer.Ordinal);
        var exported = Directory.EnumerateFiles(folder, "seed-*.json").Select(path => Path.GetFileName(path.AsSpan()).ToString())
            .ToHashSet(StringComparer.Ordinal);
        if (!expected.SetEquals(exported))
            throw new InvalidOperationException($"Mixed export differs from the requested roster. Missing {string.Join(", ", expected.Except(exported))}. Unexpected {string.Join(", ", exported.Except(expected))}.");

        var clock = Stopwatch.StartNew();
        bool accepted = true;
        try
        {
            MapWindowOracleReceipt.ValidateGenerated(folder, receipt);
        }
        catch (InvalidOperationException refusal)
        {
            Console.Error.WriteLine(refusal.Message);
            accepted = false;
        }
        Console.WriteLine(FormattableString.Invariant($"C# receipt time {clock.Elapsed.TotalSeconds:F2} seconds"));
        if (Environment.GetEnvironmentVariable("TIMING_OUTPUT") is { Length: > 0 } output)
            File.Copy(receipt, Path.Combine(output, "map-window-oracle-receipt.txt"), overwrite: true);
        return accepted;
    }

    static bool Run(string program, string suite, int first, int count, string? export = null, string? receipt = null,
        string? kind = null, int minimumCompared = 0)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("--test-suite=" + suite);
        start.ArgumentList.Add("--khaoz-expect-cases=" + (suite == "map_window_oracle_mixed" ? "2" : "1"));
        foreach (string key in start.Environment.Keys.Where(key => key.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(key);
        start.Environment[Prefix + "HOSTED"] = "1";
        start.Environment[Prefix + "FIRST_SEED"] = first.ToString(CultureInfo.InvariantCulture);
        start.Environment[Prefix + "SEEDS"] = count.ToString(CultureInfo.InvariantCulture);
        start.Environment[Prefix + "MIX_SEEDS"] = count.ToString(CultureInfo.InvariantCulture);
        start.Environment[Prefix + "PAIR_MATRIX"] = "1";
        if (export is not null)
        {
            start.Environment[Prefix + "SAVE"] = export;
            start.Environment[Prefix + "EXPORT_ONLY"] = "1";
        }
        if (receipt is not null)
            start.Environment[Prefix + "RECEIPT"] = receipt;
        if (kind is not null)
        {
            start.Environment[Prefix + "KIND"] = kind;
            start.Environment[Prefix + "FAMILY_INDEXED"] = "1";
            start.Environment[Prefix + "MIN_COMPARED_WINDOWS"] = minimumCompared.ToString(CultureInfo.InvariantCulture);
        }
        string phase = export is not null ? "mixed export" : kind ?? suite;
        Console.WriteLine($"Running {phase}");
        var clock = Stopwatch.StartNew();
        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {program}.");
        while (child.StandardOutput.ReadLine() is { } line)
        {
            Console.WriteLine(line);
            if (GroupLine.Match(line) is { Success: true } found)
                Groups.Add((phase, found.Groups["name"].Value, found.Groups["verdict"].Value, Number("windows"), Number("seeds")));
            int Number(string name) => int.Parse(found.Groups[name].ValueSpan, CultureInfo.InvariantCulture);
        }
        child.WaitForExit();
        Console.WriteLine(FormattableString.Invariant($"{phase} exit {child.ExitCode}, {clock.Elapsed.TotalSeconds:F2} seconds"));
        return child.ExitCode == 0;
    }
}
