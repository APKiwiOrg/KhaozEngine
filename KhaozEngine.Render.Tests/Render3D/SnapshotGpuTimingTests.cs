using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu.Performance;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class SnapshotGpuTimingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvesTheCurrentFramesElapsedTicksInMilliseconds(bool previousFrameWasPending)
    {
        using var device = new GpuPerfTimestampTestDevice();
        using var commands = (GpuPerfTimestampTestCommands)device.CreateCommandList();
        using var pool = (GpuPerfTimestampTestPool)device.CreateTimestampPool(2);
        using var fence = device.CreateFence();
        var timing = new SnapshotGpuTiming(pool, fence, commands);
        pool.Period = 2.5;

        if (previousFrameWasPending)
        {
            Record(3_600_000);
            Assert.Null(timing.Resolve());
            commands.Begin();
            Assert.False(timing.Begin(commands));
            commands.End();
            device.WaitForIdle();
        }

        Record(1_600_000);
        device.WaitForIdle();
        Assert.Equal(4d, timing.Resolve());

        void Record(ulong elapsedTicks)
        {
            commands.Begin();
            Assert.True(timing.Begin(commands));
            timing.End();
            commands.End();
            pool.ElapsedTicks = [0, elapsedTicks];
            device.Submit(commands, fence);
        }
    }
}
