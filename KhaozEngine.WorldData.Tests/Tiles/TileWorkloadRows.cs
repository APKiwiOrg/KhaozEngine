using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace KhaozEngine.Tests.WorldData;

/// <summary>The rows of one workload run, written as each one is measured.</summary>
internal sealed class TileWorkloadRows
{
    internal const string ManagedSide = "managed", NativeSide = "native", Open = "open", Kernel = "kernel", Whole = "whole";
    private const string NotThere = "not there";

    internal readonly record struct Cost(TimeSpan Time, long Bytes);

    private readonly TextWriter _target;

    internal TileWorkloadRows(TextWriter target)
    {
        _target = target;
        Write("case", "side", "part", "calls", "total_us", "ns_per_call", "bytes", "first_us");
    }

    /// <summary>Writes the fastest of seven equal measurements, and the time of the one before them, which also compiles the code.</summary>
    internal void Add(string name, string side, string part, int calls, Func<Cost> measure)
    {
        double first = measure().Time.TotalMicroseconds;
        var (time, bytes) = measure();
        for (int i = 1; i < 7; i++)
            if (measure() is var next && next.Time < time) (time, bytes) = next;
        Write(name, side, part, Text(calls), Text(time.TotalMicroseconds), Text(time.TotalNanoseconds / calls), Text(bytes), Text(first));

        static string Text(IFormattable value) => value.ToString(value is double ? "F1" : null, CultureInfo.InvariantCulture);
    }

    /// <summary>A case that managed code cannot call.</summary>
    internal void AddMissing(string name) => Write(name, NativeSide, Kernel, NotThere, NotThere, NotThere, NotThere, NotThere);

    internal static Cost Of(Action run) => Of(run, static run => run());

    /// <summary>The cost of one run on a collected heap.</summary>
    internal static Cost Of<T>(T input, Action<T> run) where T : allows ref struct
    {
        NativeImports.Link();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        run(input);
        var time = Stopwatch.GetElapsedTime(start);
        return new(time, GC.GetAllocatedBytesForCurrentThread() - bytes);
    }

    private void Write(params string[] fields)
    {
        _target.WriteLine(string.Join('\t', fields));
        _target.Flush();
    }
}
