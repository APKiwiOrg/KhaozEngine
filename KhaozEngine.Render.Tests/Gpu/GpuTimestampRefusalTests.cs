using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class GpuTimestampRefusalTests
{
    [Fact]
    public void BatchStateRefusalsCarryTheirCursorAndKeepTheOriginalCatch()
    {
        var state = new GpuTimestampPoolState(3);
        var idle = Assert.Throws<GpuTimestampStateException>(() => state.Write(0));
        Assert.IsAssignableFrom<InvalidOperationException>(idle);
        Assert.Equal(GpuTimestampRefusal.BatchNotRecording, idle.Reason);
        Assert.Equal("Write", idle.Command);
        state.Begin(3);
        var unresolved = Assert.Throws<GpuTimestampStateException>(() => state.Begin(2));
        Assert.Equal(GpuTimestampRefusal.UnresolvedBatch, unresolved.Reason);
        Assert.Equal(3u, unresolved.Count);
        var index = Assert.Throws<GpuTimestampStateException>(() => state.Write(1));
        Assert.Equal(GpuTimestampRefusal.IndexOutOfSequence, index.Reason);
        Assert.Equal(1u, index.Index);
        Assert.Equal(0u, index.ExpectedIndex);
        Assert.Equal(3u, index.Count);
        var prefix = Assert.Throws<GpuTimestampStateException>(() => state.ValidateTimestampEnd(2));
        Assert.Equal(GpuTimestampRefusal.TailPrefixIncomplete, prefix.Reason);
        Assert.Equal(0u, prefix.ExpectedIndex);
        Assert.Equal(2u, prefix.FinalIndex);
        Assert.Equal(3u, prefix.Count);
        var incomplete = Assert.Throws<GpuTimestampStateException>(state.End);
        Assert.Equal(GpuTimestampRefusal.IncompleteBatch, incomplete.Reason);
        Assert.Equal(0u, incomplete.WrittenCount);
        Assert.Equal(3u, incomplete.Count);
        var pending = Assert.Throws<GpuTimestampStateException>(state.Resolved);
        Assert.Equal(GpuTimestampRefusal.BatchNotEnded, pending.Reason);
        Assert.Equal("Resolved", pending.Command);
        Assert.Equal(3u, pending.Count);
        state.Write(0);
        state.Write(1);
        state.ValidateTimestampEnd(2);
        state.Write(2);
        state.End();
        state.Resolved();
    }
}
