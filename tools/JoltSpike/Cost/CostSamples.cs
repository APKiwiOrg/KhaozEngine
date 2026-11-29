using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Tests.Render3D;

namespace JoltSpike.Cost;

internal sealed record CostIdentity(string Recipe, string Digest, string Host, string Flags);
internal sealed record PairedCost(double BaselineP50, double CandidateP50, long BaselineP95, long CandidateP95,
    double P50Ratio, double P95Ratio);

internal static class CostSamples
{
    internal static PairedCost Compare(CostIdentity baselineIdentity, ReadOnlySpan<long> baseline,
        CostIdentity candidateIdentity, ReadOnlySpan<long> candidate)
    {
        if (baselineIdentity != candidateIdentity || baseline.IsEmpty || baseline.Length != candidate.Length)
            throw new ArgumentException("Paired cases must share identity and have equal positive sample counts.");
        var (baselineMedian, baselineTail) = Summarize(baseline);
        var (candidateMedian, candidateTail) = Summarize(candidate);
        if (baselineMedian == 0 || baselineTail == 0)
            throw new ArgumentException("A zero baseline cannot form a ratio.", nameof(baseline));
        return new(baselineMedian, candidateMedian, baselineTail, candidateTail,
            candidateMedian / baselineMedian, (double)candidateTail / baselineTail);
    }

    private static (double Median, long Tail) Summarize(ReadOnlySpan<long> samples)
    {
        long[] ordered = samples.ToArray();
        Array.Sort(ordered);
        if (ordered[0] < 0)
            throw new ArgumentOutOfRangeException(nameof(samples));
        int rank = (int)((95L * ordered.Length + 99) / 100);
        return (ordered[(ordered.Length - 1) / 2] / 2d + ordered[ordered.Length / 2] / 2d, ordered[rank - 1]);
    }
}

internal static class CostFixtures
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
    };

    internal static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    internal static T Read<T>(string path) => Read<T>(File.ReadAllBytes(path));

    internal static T Read<T>(ReadOnlySpan<byte> source) => JsonSerializer.Deserialize<T>(source, Json)
        ?? throw new InvalidDataException("The cost fixture is empty.");

    internal static string Digest<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value, Json)));
}

internal readonly record struct CostWindow(long WallTicks, long CallerCpuNanoseconds, long ProcessCpuNanoseconds,
    long CallerManagedBytes, long ProcessManagedBytes, long? WorkerCpuNanoseconds, long? NativeAllocatedBytes);

internal readonly record struct CostClock(long Wall, long ThreadCpu, long ProcessCpu, long CallerBytes, long ManagedBytes)
{
    internal static CostClock Start(Process process)
    {
        long total = GC.GetTotalAllocatedBytes(precise: true);
        long caller = GC.GetAllocatedBytesForCurrentThread();
        long processCpu = process.TotalProcessorTime.Ticks;
        long thread = ThreadCpuClock.Read() ?? throw new PlatformNotSupportedException("Thread CPU clock unavailable.");
        return new(Stopwatch.GetTimestamp(), thread, processCpu, caller, total);
    }

    internal CostWindow Finish(Process process)
    {
        long wall = Stopwatch.GetTimestamp() - Wall;
        long thread = ThreadCpuClock.Read() ?? throw new PlatformNotSupportedException("Thread CPU clock unavailable.");
        long processCpu = process.TotalProcessorTime.Ticks;
        long caller = GC.GetAllocatedBytesForCurrentThread() - CallerBytes;
        long total = GC.GetTotalAllocatedBytes(precise: true) - ManagedBytes;
        return new(wall, thread - ThreadCpu, (processCpu - ProcessCpu) * 100, caller, total, null, null);
    }
}
