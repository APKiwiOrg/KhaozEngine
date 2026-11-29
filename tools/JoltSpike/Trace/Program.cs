using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using KhaozEngine.Physics.Jolt;

namespace JoltSpike.Trace;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["compare", var expected, var actual])
                return Compare(expected, actual);
            if (args.Length is 7 or 9 && args[0] == "run")
                return Run(args.AsSpan(1));

            return Usage();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or
            InvalidOperationException or KeyNotFoundException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
    }

    private static int Run(ReadOnlySpan<string> args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index += 2)
            if (!options.TryAdd(args[index], args[index + 1]))
                return Usage();

        if (!options.Remove("--fixture", out string? fixturePath) || !options.Remove("--output", out string? output) ||
            !options.Remove("--workers", out string? workers) || workers is not ("single" or "bounded"))
            return Usage();
        ulong? restore = null;
        if (options.Remove("--restore-tick", out string? requested))
        {
            if (!ulong.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out ulong tick) || tick == 0)
                return Usage();
            restore = tick;
        }
        if (options.Count != 0)
            return Usage();

        using var fixture = File.OpenRead(fixturePath);
        TraceFile result = FixtureRunner.Run(PhysicsFixtureStream.Read(fixture),
            workers == "single" ? JoltWorkerMode.Single : JoltWorkerMode.Pool, restore);
        using var trace = File.Create(output);
        JsonSerializer.Serialize(trace, result);
        Console.WriteLine(FormattableString.Invariant($"ticks={result.Ticks.Length}"));
        return 0;
    }

    private static int Compare(string expectedPath, string actualPath)
    {
        using var expected = File.OpenRead(expectedPath);
        using var actual = File.OpenRead(actualPath);
        var difference = CanonicalTickFields.FirstDifference(ReadTrace(expected), ReadTrace(actual));
        if (difference is not { } first)
        {
            Console.WriteLine("mismatches=0");
            return 0;
        }

        Console.Error.WriteLine(FormattableString.Invariant(
            $"tick={first.Tick} field={first.Path} expected={Bits(first.Expected)} actual={Bits(first.Actual)}"));
        return 1;
    }

    private static TraceFile ReadTrace(Stream input)
    {
        TraceFile? trace = JsonSerializer.Deserialize<TraceFile>(input);
        if (trace?.Ticks is not { Length: > 0 })
            throw new InvalidDataException("The trace contains no ticks.");

        ulong previous = 0;
        foreach (var tick in trace.Ticks)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            if (tick.Tick != previous + 1 || tick.Fields is not { Length: > 0 })
                throw new InvalidDataException("The trace has an invalid tick.");
            foreach (var field in tick.Fields)
                if (string.IsNullOrEmpty(field.Path) || !paths.Add(field.Path))
                    throw new InvalidDataException("The trace has an invalid field path.");
            previous = tick.Tick;
        }
        return trace;
    }

    private static string Bits(ulong? bits) => bits is { } value
        ? FormattableString.Invariant($"0x{value:X16}")
        : "missing";

    private static int Usage()
    {
        Console.Error.WriteLine("JoltSpike.Trace run --fixture <stream> --workers single|bounded --output <trace> [--restore-tick <tick>]");
        Console.Error.WriteLine("JoltSpike.Trace compare <expected> <actual>");
        return 2;
    }
}
