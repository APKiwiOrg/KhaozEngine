using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tools.PhysicsTrace;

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
        var operations = PhysicsFixtureStream.Read(fixture);
        TraceFile result = FixtureRunner.Run(operations,
            workers == "single" ? JoltWorkerMode.Single : JoltWorkerMode.Pool, restore);
        int expected = System.Linq.Enumerable.Count(operations, operation => operation is Sample);
        if (result.Ticks.Length != expected || result.RestoredTick != restore)
            throw new InvalidDataException("The trace did not sample the complete recipe and requested restore.");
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

    private sealed record EncodedTrace(EncodedTick[] Ticks, ulong? RestoredTick);
    private sealed record EncodedTick(ulong Tick, TraceScalar[] Fields, byte[]? Hash);

    internal static TraceFile ReadTrace(Stream input)
    {
        var trace = JsonSerializer.Deserialize<EncodedTrace>(input);
        if (trace?.Ticks is not { Length: > 0 })
            throw new InvalidDataException("The trace contains no ticks.");

        var ticks = new PhysicsTickRecord[trace.Ticks.Length];
        for (int index = 0; index < ticks.Length; index++)
        {
            var encoded = trace.Ticks[index];
            var paths = new HashSet<string>(StringComparer.Ordinal);
            if (encoded is null || encoded.Tick != (ulong)index + 1 || encoded.Fields is not { Length: > 0 })
                throw new InvalidDataException("The trace has an invalid tick.");
            foreach (var field in encoded.Fields)
                if (string.IsNullOrEmpty(field.Path) || !paths.Add(field.Path))
                    throw new InvalidDataException("The trace has an invalid field path.");
            var tick = new PhysicsTickRecord(encoded.Tick, encoded.Fields);
            if (!encoded.Hash.AsSpan().SequenceEqual(tick.Hash))
                throw new InvalidDataException(FormattableString.Invariant($"The trace digest differs at tick {tick.Tick}."));
            ticks[index] = tick;
        }
        return new TraceFile(ticks, trace.RestoredTick);
    }

    private static string Bits(ulong? bits) => bits is { } value
        ? FormattableString.Invariant($"0x{value:X16}")
        : "missing";

    private static int Usage()
    {
        Console.Error.WriteLine("PhysicsTrace run --fixture <stream> --workers single|bounded --output <trace> [--restore-tick <tick>]");
        Console.Error.WriteLine("PhysicsTrace compare <expected> <actual>");
        return 2;
    }
}
