using System.Collections.Generic;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileNativePressureTests
{
    private readonly List<long> _told = [];
    private readonly TileNativePressure _pressure;

    public TileNativePressureTests() => _pressure = new(_told.Add, bytes => _told.Add(-bytes));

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
}
