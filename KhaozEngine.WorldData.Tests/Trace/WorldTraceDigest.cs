using System;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace KhaozEngine.Tests.WorldData.Trace;

/// <summary>Holds the ordered SHA-256 digests of a trace and its named steps.</summary>
internal sealed record WorldTraceDigest(string Sha256, ImmutableArray<(string Name, string Sha256)> Steps)
{
    public static WorldTraceDigest Compute(WorldTraceWriter trace)
    {
        ReadOnlySpan<byte> bytes = trace.Bytes;
        var steps = trace.Steps;
        var digests = ImmutableArray.CreateBuilder<(string Name, string Sha256)>(steps.Count);
        for (int i = 0; i < steps.Count; i++)
        {
            (string name, int start) = steps[i];
            int end = i + 1 < steps.Count ? steps[i + 1].Offset : bytes.Length;
            digests.Add((name, Hash(bytes[start..end])));
        }

        return new WorldTraceDigest(Hash(bytes), digests.MoveToImmutable());
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
