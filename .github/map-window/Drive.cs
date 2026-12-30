using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace HostedWindows;

/// <summary>Asks the managed and the native side for the same windows in turn and compares what they make.</summary>
internal static class Drive
{
    private const int Rounds = 25;
    private const double Limit = 1.5;
    private static readonly string[] Steps = ["a capture", "b compute", "c rows"];

    private sealed class Side : IDisposable
    {
        private readonly Process process;

        internal Side(string name, string program, IEnumerable<string> arguments, bool tiered = true)
        {
            Name = name;
            var start = new ProcessStartInfo(program, arguments)
                { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (string variable in start.Environment.Keys.Where(key => key.ToLowerInvariant() is
                         "dotnet_tieredcompilation" or "complus_tieredcompilation" or "dotnet_tieredpgo" or "complus_tieredpgo")
                         .ToArray())
                start.Environment.Remove(variable);
            start.Environment["DOTNET_PROCESSOR_COUNT"] = "1";
            if (!tiered) start.Environment["DOTNET_TieredCompilation"] = "0";
            process = Process.Start(start)!;
            Ready = Read("READY");
            Sizes = Array.ConvertAll(Ready[^1].Split(','), long.Parse);
        }

        internal string Name { get; }
        internal string[] Ready { get; }
        internal long[] Sizes { get; }

        internal string[] Ask(int window)
        {
            process.StandardInput.WriteLine(window);
            process.StandardInput.Flush();
            var fields = Read("R");
            return fields.Length == 6 ? fields : throw new InvalidDataException($"{Name}: {string.Join('\t', fields)}");
        }

        internal void Finish()
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(30_000) || process.ExitCode != 0)
                throw new InvalidOperationException($"{Name} failed after its last round.");
        }

        public void Dispose()
        {
            if (!process.HasExited) process.Kill();
            process.Dispose();
        }

        private string[] Read(string kind)
        {
            var fields = process.StandardOutput.ReadLine()?.Split('\t')
                         ?? throw new InvalidOperationException($"{Name} stopped sending results.");
            return fields[0] == kind ? fields : throw new InvalidDataException($"{Name}: {string.Join('\t', fields)}");
        }
    }

    internal static void Time(int rounds)
    {
        string maps = Directory.CreateTempSubdirectory("map-window-").FullName;
        try
        {
            PlantMaps.Write(maps);
            Run(maps, rounds > 0 ? rounds : Rounds, timed: true);
        }
        finally
        {
            Directory.Delete(maps, recursive: true);
        }
    }

    internal static void Compare(string maps) => Run(maps, 1, timed: false);

    private static void Run(string maps, int rounds, bool timed)
    {
        string[] windows = [.. File.ReadLines(Path.Combine(maps, "windows.tsv"))
            .Where(row => row.StartsWith("W\t", StringComparison.Ordinal)).Select(row => row.Split('\t')[1])];
        string folder = Environment.GetEnvironmentVariable("TIMING_NATIVE")
                        ?? throw new InvalidOperationException("TIMING_NATIVE names no folder with map_window_probe.");
        string probe = Path.Combine(folder, OperatingSystem.IsWindows() ? "map_window_probe.exe" : "map_window_probe");
        string self = typeof(Drive).Assembly.Location;
        var sides = new List<Side>();
        try
        {
            sides.Add(new("C# default", "dotnet", [self, "serve", maps]));
            if (timed) sides.Add(new("C# no tiering", "dotnet", [self, "serve", maps], tiered: false));
            sides.Add(new("C++", probe, [maps, sides[0].Ready[1]]));

            var proofs = new string?[windows.Length];
            var plants = new int[windows.Length];
            var best = sides.Select(_ => windows.Select(_ => Enumerable.Repeat(long.MaxValue, 4).ToArray()).ToArray()).ToArray();
            for (int round = 0; round < rounds; round++)
                for (int window = 0; window < windows.Length; window++)
                    for (int turn = 0; turn < sides.Count; turn++)
                    {
                        int side = (round + window + turn) % sides.Count;
                        var fields = sides[side].Ask(window);
                        plants[window] = int.Parse(fields[4], CultureInfo.InvariantCulture);
                        proofs[window] ??= fields[5];
                        if (fields[5] != proofs[window])
                            throw new InvalidDataException($"Round {round}, {windows[window]}, {sides[side].Name}: the sides "
                                                           + $"differ.\nexpected {proofs[window]}\nfound    {fields[5]}");
                        if (timed && (plants[window] == 0 || fields[5].Contains("refused", StringComparison.Ordinal)))
                            throw new InvalidDataException($"{windows[window]} grows no plant, {fields[5]}");
                        long[] times = [.. fields[1..4].Select(long.Parse)];
                        var kept = best[side][window];
                        for (int step = 0; step < 3; step++) kept[step] = Math.Min(kept[step], times[step]);
                        kept[3] = Math.Min(kept[3], times.Sum());
                    }
            foreach (var side in sides) side.Finish();
            if (timed) Report(rounds, windows, plants, sides, best);
            else Coverage(maps, windows, plants, proofs!);
        }
        finally
        {
            sides.ForEach(side => side.Dispose());
        }
    }

    private static void Coverage(string maps, string[] windows, int[] plants, string[] proofs)
    {
        bool Refused(string proof) => proof.Contains("refused", StringComparison.Ordinal);
        var made = proofs.Where(proof => !Refused(proof)).SelectMany(proof => proof.Split(';'))
            .Select(row => row.Split(':')[0]).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);
        var expected = File.ReadAllLines(Path.Combine(maps, "expected.txt"));
        Console.WriteLine($"EQUAL {windows.Length} windows, {proofs.Count(Refused)} refused alike, {made.Count} chunks made, "
                          + $"{expected.Count(made.Contains)} of {expected.Length} advertised chunks covered, {plants.Sum()} plants");
        foreach (var (window, proof) in windows.Zip(proofs).Where(row => Refused(row.Second)).Take(8))
            Console.WriteLine($"REFUSED {window} {proof}");
    }

    private static void Report(int rounds, string[] windows, int[] plants, List<Side> sides, long[][][] best)
    {
        static string Milliseconds(long value) => (value * 1e-6).ToString("F3", CultureInfo.InvariantCulture);
        static string Ratio(double value) => value.ToString("F2", CultureInfo.InvariantCulture);
        static string Row(string head, IEnumerable<string> cells) => $"{head} | {string.Join(" | ", cells)}\n";

        long[][] totals = [.. best.Select(rows => Enumerable.Range(0, 4).Select(step => rows.Sum(row => row[step])).ToArray())];
        int native = sides.Count - 1;
        int better = Enumerable.Range(0, native).MinBy(side => totals[side][3]);
        double[] ratios = [.. Enumerable.Range(0, 4).Select(step => (double)totals[better][step] / totals[native][step])];
        string clock = OperatingSystem.IsLinux() ? "thread CPU" : OperatingSystem.IsWindows() ? "wall" : "wall, not a measurement";
        var text = new StringBuilder($"{clock}, smallest of {rounds} rounds, ms\n");
        text.Append(Row("side", [.. Steps, "a to c"]));
        for (int side = 0; side < sides.Count; side++) text.Append(Row(sides[side].Name, totals[side].Select(Milliseconds)));
        text.Append(Row($"{sides[better].Name} over C++", ratios.Select(Ratio)));
        text.Append(Row("window | plants", [.. sides.Select(side => $"{side.Name} a to c"),
            .. sides.Select(side => $"{side.Name} map metadata bytes")]));
        for (int window = 0; window < windows.Length; window++)
            text.Append(Row($"{windows[window]} | {plants[window]}", [.. best.Select(rows => Milliseconds(rows[window][3])),
                .. sides.Select(side => side.Sizes[window].ToString(CultureInfo.InvariantCulture))]));
        text.Append(Row("map metadata bytes, all windows", sides.Select(side => $"{side.Name} {side.Sizes.Sum()}")));
        text.Append(CultureInfo.InvariantCulture,
            $"RATIO {ratios[3]:F2} against {Limit}, {windows.Length} windows agree in every round\n");
        Console.Write(text);
    }
}
