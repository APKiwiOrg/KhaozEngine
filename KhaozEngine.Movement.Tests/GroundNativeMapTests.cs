using System;
using System.Numerics;
using System.Threading;
using KhaozEngine.Movement;
using Xunit;
using static KhaozEngine.Tests.Movement.SegmentAdmissionFixture;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundNativeMapTests
{
    private static readonly Vector3 From = new(0.5f, 0f, 0.5f);
    private static readonly Vector3 To = new(2.5f, 0f, 0.5f);

    [Fact]
    public void AProfileThatNobodyAsksMakesNoNativeMap()
    {
        GroundNavigation navigation = Flat(3, 1, 0f);

        Assert.False(navigation.HasNativeViewForTests);
        Assert.True(navigation.AllowsSegment(From, To));
        Assert.True(navigation.HasNativeViewForTests);
    }

    [Fact]
    public void EightFirstCallersShareOneNativeMap()
    {
        GroundNavigation navigation = Flat(64, 64, 0f);
        var seen = new GroundNativeHandle[8];
        using var start = new Barrier(seen.Length);
        var callers = new Thread[seen.Length];
        for (int i = 0; i < callers.Length; i++)
        {
            int slot = i;
            callers[i] = new Thread(() =>
            {
                start.SignalAndWait();
                seen[slot] = navigation.NativeView;
            });
            callers[i].Start();
        }
        foreach (Thread caller in callers) caller.Join();

        Assert.All(seen, view => Assert.Same(seen[0], view));
    }

    [Fact]
    public void AViewKeepsAnsweringAfterItsSourceIsCollected()
    {
        (GroundNavigation view, WeakReference source) = ViewOfADroppedSource();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(source.IsAlive);
        Assert.True(view.AllowsSegment(From, new Vector3(0.75f, 0f, 0.5f)));
        Assert.False(view.AllowsSegment(From, To));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (GroundNavigation, WeakReference) ViewOfADroppedSource()
    {
        GroundNavigation source = Flat(3, 1, 0f, (x, _) => x == 1 ? 1u : 0u);
        return (source.ExcludingAreas(1u), new WeakReference(source));
    }
}
