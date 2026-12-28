using System;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class SilkWindowLifecycleTests
{
    [Theory]
    [Trait("Issue", "2357")]
    [InlineData(true)]
    [InlineData(false)]
    public void ALateGpuClosesOnceTheEventsOfTheHiddenWindowRan(bool drain)
    {
        var host = new Host { CloseRetry = TimedRetry(out _) };
        var window = host.Open();
        window.Show();
        MakeLate(host, drain);
        int turns = 0;
        host.OnEvents = () =>
        {
            Assert.False(host.Visible);
            Assert.Equal(drain, host.CommandsAlive);
            window.Dispose();
            Assert.True(host.Alive);
            Assert.True(host.GpuHoldsWindow);
            if (++turns == 3) (host.DrainFailure, host.GpuCloseFailure) = (null, null);
        };

        window.Dispose();

        Assert.Equal(3, turns);
        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.False(host.Alive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWindowStaysVisibleUntilTheGpuHasFinishedItsLastFrame(bool drain)
    {
        var host = new Host { CloseRetry = TimedRetry(out _) };
        var window = host.Open();
        window.Show();
        MakeLate(host, drain, hidingReturnsFrames: false);
        int turns = 0;
        host.OnEvents = () =>
        {
            Assert.Equal(turns < 2, host.Visible);
            if (++turns == 2) MakeLate(host, drain);
            if (turns == 4) (host.DrainFailure, host.GpuCloseFailure) = (null, null);
        };

        window.Dispose();

        Assert.Equal(4, turns);
        Assert.False(host.Alive);
    }

    [Theory]
    [Trait("Issue", "2357")]
    [InlineData(true)]
    [InlineData(false)]
    public void AGpuThatNeverFinishesIsGivenUpInTimeAndCanBeClosedLater(bool drain)
    {
        var retry = TimedRetry(out var waited);
        var host = new Host { CloseRetry = retry };
        var window = host.Open();
        window.Show();
        var pending = MakeLate(host, drain);

        Assert.Same(pending, Record.Exception(window.Dispose));
        Assert.InRange(waited(), 1, retry.LimitMilliseconds);
        Assert.False(host.Visible);
        Assert.True(host.Alive);
        Assert.True(host.GpuHoldsWindow);

        (host.DrainFailure, host.GpuCloseFailure) = (null, null);
        window.Dispose();
        Assert.False(host.Alive);
    }

    [Fact]
    [Trait("Issue", "2357")]
    public void AGpuThatIsReadyIsClosedWithoutAWait()
    {
        bool processed = false;
        var host = new Host { CloseRetry = TimedRetry(out var waited), OnEvents = () => processed = true };

        host.Open().Dispose();

        Assert.Equal(0, waited());
        Assert.False(processed);
        Assert.False(host.Alive);
    }

    [Theory]
    [Trait("Issue", "2357")]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailureOnItsWayOutSurvivesALateClose(bool fromTheGame)
    {
        var failure = new InvalidOperationException();
        var host = new Host { CloseRetry = TimedRetry(out _) };
        host.OnEvents = () => host.GpuCloseFailure = null;

        Assert.Same(failure, Record.Exception(() =>
        {
            using var window = host.Open();
            host.GpuCloseFailure = new PendingCloseException();
            if (fromTheGame) throw failure;
            host.DrainFailure = failure;
        }));
        Assert.False(host.Alive);
    }

    // Time passes only in the pauses.
    static GpuCloseRetry TimedRetry(out Func<long> waited)
    {
        long now = 0;
        waited = () => now;
        return new() { Clock = () => now, Pause = pause => now += pause };
    }

    static PendingCloseException MakeLate(Host host, bool drain, bool hidingReturnsFrames = true)
    {
        var pending = new PendingCloseException(hidingReturnsFrames);
        if (drain) host.DrainFailure = pending;
        else host.GpuCloseFailure = pending;
        return pending;
    }
}
