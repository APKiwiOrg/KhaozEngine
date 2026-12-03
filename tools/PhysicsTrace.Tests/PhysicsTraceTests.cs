using System;
using System.IO;
using System.Text.Json;
using KhaozEngine.Tools.PhysicsTrace;
using Xunit;

namespace KhaozEngine.Tests.Tools.PhysicsTrace;

public sealed class PhysicsTraceTests
{
    [Fact]
    public void TraceDiffNamesFirstChangedScalar()
    {
        PhysicsTickRecord first = new(12, [new("body[4].linear.x", 0x3f800000)]);
        PhysicsTickRecord changed = new(12, [new("body[4].linear.x", 0x40000000)]);
        var expected = new TraceFile([first]);
        var actual = new TraceFile([changed]);

        Assert.Equal(new TraceDifference(12, "body[4].linear.x", 0x3f800000, 0x40000000),
            CanonicalTickFields.FirstDifference(expected, actual));
        Assert.False(CanonicalTickFields.Hash(first).AsSpan().SequenceEqual(CanonicalTickFields.Hash(changed)));
    }

    [Fact]
    public void TraceReaderRefusesACorruptStoredDigest()
    {
        var tick = new PhysicsTickRecord(1, [new("body[1].linear.x", 1)]);
        using var control = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new TraceFile([tick])));
        Assert.Equal(tick.Hash, Program.ReadTrace(control).Ticks[0].Hash);

        byte[] invalid = tick.Hash;
        invalid[0] ^= 1;
        using var corrupt = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new { Ticks = new[] { new { tick.Tick, tick.Fields, Hash = invalid } } }));
        Assert.Throws<InvalidDataException>(() => Program.ReadTrace(corrupt));
    }
}
