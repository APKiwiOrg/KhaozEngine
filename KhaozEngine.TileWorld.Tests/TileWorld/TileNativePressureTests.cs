using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileNativePressureTests
{
    private readonly List<long> _told = [];
    private readonly TileNativePressure _pressure;

    public TileNativePressureTests() => _pressure = new(Tell, bytes => Tell(-bytes));

    private void Tell(long bytes)
    {
        lock (_told) _told.Add(bytes);
    }

    [Fact]
    public void MemoryThatReplacesOtherMemoryIsNotToldAgain()
    {
        _pressure.Hold(100_000);
        for (int i = 0; i < 1000; i++)
        {
            _pressure.Drop(60_000);
            _pressure.Hold(60_000);
        }
        Assert.Equal([100_000], _told);
    }

    [Fact]
    public void GrowthIsToldInFullAndAFallOnceItIsLarge()
    {
        const long block = TileNativePressure.Slack / 4;
        for (int i = 0; i < 8; i++) _pressure.Hold(block);
        Assert.Equal([block, block, block, block, block, block, block, block], _told);
        _told.Clear();
        for (int i = 0; i < 5; i++) _pressure.Drop(block);
        Assert.Equal([-5 * block], _told);
        _told.Clear();
        _pressure.Hold(block);
        Assert.Equal([block], _told);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChangeThatIsHeldUpByAnotherThreadStillTellsTheTruth(bool fallFirst)
    {
        const long block = 16 * TileNativePressure.Slack;
        _pressure.Hold(block);
        Thread? other = null;
        _pressure.WhileChangingForTests = () =>
        {
            _pressure.WhileChangingForTests = null;
            other = new Thread(() => Change(!fallFirst));
            other.Start();
            // The other thread either waits for this change or, without that, is through before it.
            SpinWait.SpinUntil(() => (other.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 5000);
        };
        Change(fallFirst);
        other!.Join();
        Assert.Equal(block, _pressure.Held);
        Assert.Equal(block, _told.Sum());

        void Change(bool fall)
        {
            if (fall) _pressure.Drop(block);
            else _pressure.Hold(block);
        }
    }
}
