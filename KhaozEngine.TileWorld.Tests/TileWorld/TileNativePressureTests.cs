using System;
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

    private void Tell(long bytes) => _told.Add(bytes);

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

    /// <summary>The changes are in halves of the slack. The fall of one half is not told, so only a later change shows whether it was lost.</summary>
    [Theory]
    [InlineData(32, -1)]
    [InlineData(-32, 1)]
    [InlineData(-1, -1)]
    public void AChangeInTheMiddleOfAnotherNeitherWaitsNorGetsLost(int first, int inTheMiddle)
    {
        Change(32);
        Exception? waited = null;
        _pressure.WhileChangingForTests = () =>
        {
            var other = new Thread(() =>
            {
                // Any wait of this thread now ends with an exception.
                Thread.CurrentThread.Interrupt();
                waited = Record.Exception(() => Change(inTheMiddle));
            });
            other.Start();
            other.Join();
        };
        Change(first);
        Assert.Null(waited);
        Change(-first - inTheMiddle);
        Assert.Equal(16 * TileNativePressure.Slack, _pressure.Held);
        Assert.Equal(_pressure.Held, _told.Sum());

        void Change(int halves)
        {
            long bytes = halves * (TileNativePressure.Slack / 2);
            if (bytes > 0) _pressure.Hold(bytes);
            else _pressure.Drop(-bytes);
        }
    }
}
