using System;
using System.Collections.Generic;
using System.Numerics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

[Collection("AllocSensitive")]
public sealed class SupportCostScratchTests
{
    [Fact]
    public void ScratchInspectionCountsInlineValuesAndSharedReferencesWithinTheAllocationRegion()
    {
        var scratch = new Scratch();
        var coldSeen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var warmSeen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        using var region = SupportAllocationRegion.Start();
        long cold = SupportCostScratch.Visit(scratch, coldSeen);
        long warm = SupportCostScratch.Visit(scratch, warmSeen);
        region.Dispose();
        long expected = 64_000 * 12 + 64_000 * IntPtr.Size + 3;
        Assert.Equal(expected, cold);
        Assert.Equal(expected, warm);
    }

    readonly record struct ReferenceStorage(byte[] Bytes);

    sealed class Scratch
    {
        internal readonly Vector3[] Positions = new Vector3[64_000];
        internal readonly ReferenceStorage[] References;

        internal Scratch()
        {
            byte[] shared = new byte[3];
            References = new ReferenceStorage[64_000];
            Array.Fill(References, new(shared));
        }
    }
}
