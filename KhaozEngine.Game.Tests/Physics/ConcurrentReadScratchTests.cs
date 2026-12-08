using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

/// <summary>PB-1 scratch loans, scratch lifetime and installed support geometry publication.</summary>
public sealed class ConcurrentReadScratchTests
{
    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void AFootprintQueryFromADiagnosticObserverDuringAnOuterFootprintLeavesBothResultsCorrect()
    {
        using var jolt = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        jolt.AddStatic(new BoxShape(new Vector3(2f, 1f, 2f)), Pose.At(new Vector3(0f, -1f, 0f)));
        jolt.AddStatic(new BoxShape(new Vector3(0.25f, 0.05f, 0.25f)), Pose.At(new Vector3(0.6f, -0.02f, 0.3f)));
        var footprint = (IPhysicsSupportFootprint)jolt;
        SupportFootprintRequest outer = SupportFootprintTests.Request(), inner = SupportFootprintTests.Request(0.6f, 0.3f);
        using IPhysicsQueryLease lease = jolt.AcquireQueryReadLease();
        Captured expectedOuter = Capture(footprint, lease, outer), expectedInner = Capture(footprint, lease, inner);
        Assert.NotEqual(expectedOuter.Text, expectedInner.Text);

        Captured? nested = null;
        JoltPhysicsWorld.FootprintLoanIdentity? outerLoan = null, innerLoan = null;
        JoltPhysicsWorld.FootprintLoanIdentity? outerReturned = null, innerReturned = null;
        bool reentered = false, inColumnSetup = false, nestedLoanDuringSetup = false;
        jolt.ObserveFootprintForTests = new((loan, entering, completed) =>
        {
            if (!entering)
            {
                Assert.Equal(CapsuleFeatureStatus.Complete, completed!.Value.CurvedWork.FootprintStatus);
                if (reentered) innerReturned = loan;
                else outerReturned = loan;
                return;
            }
            if (reentered)
            {
                innerLoan = loan;
                nestedLoanDuringSetup = inColumnSetup;
            }
            else outerLoan = loan;
        });

        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (reentered || phase != ContactAllocationPhase.SupportColumnSetup) return;
            inColumnSetup = entering;
            if (entering && nested is null) Reenter();
        });
        Captured actual;
        try { actual = Capture(footprint, lease, outer); }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }
        Assert.Equal(expectedInner, nested);
        Assert.Equal(expectedOuter, actual);
        Assert.True(nestedLoanDuringSetup);
        Assert.NotNull(outerLoan);
        Assert.NotNull(innerLoan);
        Assert.NotSame(outerLoan, innerLoan);
        Assert.Same(outerLoan, outerReturned);
        Assert.Same(innerLoan, innerReturned);

        void Reenter()
        {
            reentered = true;
            try { nested = Capture(footprint, lease, inner); }
            finally { reentered = false; }
        }
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void AnExceptionLeavingAnOuterIntervalWithScratchAttachedStillReturnsIt()
    {
        using var jolt = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        jolt.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        var request = SupportFootprintTests.Request();
        using var lease = jolt.AcquireQueryReadLease();
        var expected = Capture(jolt, lease, request);
        JoltPhysicsWorld.FootprintLoanIdentity? aborted = null, returned = null, recovered = null;
        var failure = new InvalidOperationException();
        bool enteredColumnSetup = false, returnedFromColumnSetup = false;
        jolt.ObserveFootprintForTests = new((loan, entering, completion) =>
        {
            if (entering) aborted = loan;
            else
            {
                Assert.Null(completion);
                returned = loan;
                returnedFromColumnSetup = enteredColumnSetup;
            }
        });
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (entering && phase == ContactAllocationPhase.SupportColumnSetup)
            {
                enteredColumnSetup = true;
                throw failure;
            }
        });
        try { Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Capture(jolt, lease, request))); }
        finally { ContactAllocationDiagnostics.SetObserver(prior); }
        Assert.NotNull(aborted);
        Assert.Same(aborted, returned);
        Assert.True(returnedFromColumnSetup);
        jolt.ObserveFootprintForTests = new((loan, entering, _) =>
        {
            if (entering) recovered = loan;
        });
        Assert.Equal(expected, Capture(jolt, lease, request));
        Assert.Same(aborted, recovered);
    }

    [Fact]
    public void AnObserverBlockedInsideAColdCaptureDoesNotStallAnotherReaderOfTheSameKey()
    {
        using BepuPhysicsWorld world = CompoundWorld(out _);
        InstalledSupportGeometryCache cache = Cache(world);
        SupportFootprintRequest request = SupportFootprintTests.Request(0.1f, 0.2f);
        string expected;
        using (BepuPhysicsWorld serial = CompoundWorld(out _)) expected = Query(serial, request);
        var results = new string[2];
        using (var barrier = new Barrier(2))
        {
            BoundedThread[] readers = [.. Enumerable.Range(0, 2).Select(slot => BoundedThread.Start(() =>
            {
                bool arrived = false;
                ContactAllocationDiagnostics.SetObserver((phase, entering) =>
                {
                    // Each reader waits inside its own cold capture until the other reader is inside one too.
                    if (arrived || !entering || phase != ContactAllocationPhase.SupportLocalValidation) return;
                    arrived = true;
                    BoundedThread.Arrive(barrier);
                });
                try
                {
                    using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
                    results[slot] = Capture((IPhysicsSupportFootprint)world, lease, request).Text;
                }
                finally { ContactAllocationDiagnostics.SetObserver(null); }
            }))];
            foreach (BoundedThread reader in readers) reader.Join();
        }
        Assert.Equal(1, cache.Constructions);
        Assert.Equal(2, cache.Captures);
        Assert.All(results, result => Assert.Equal(expected, result));
        Assert.Equal(expected, Query(world, request));
        Assert.Equal(1, cache.Constructions);
        Assert.Equal(2, cache.Captures);
    }

    static BepuPhysicsWorld CompoundWorld(out StaticHandle owner)
    {
        var world = new BepuPhysicsWorld(Vector3.Zero);
        owner = world.AddStatic(new CompoundShape(
        [
            new CompoundChild(new BoxShape(new Vector3(1f, 0.5f, 2f)), Pose.At(new Vector3(-1f, 0f, 0f))),
            new CompoundChild(new BoxShape(new Vector3(1f, 0.5f, 2f)), Pose.At(new Vector3(1f, 0f, 0f))),
        ]), Pose.At(new Vector3(0f, -0.5f, 0f)));
        return world;
    }

    static InstalledSupportGeometryCache Cache(BepuPhysicsWorld world) => world.InstalledSupportGeometryForTests;

    static string Query(BepuPhysicsWorld world, SupportFootprintRequest request)
    {
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        return Capture(world, lease, request).Text;
    }

    readonly record struct Captured(string Text);

    static Captured Capture(IPhysicsSupportFootprint footprint, IPhysicsQueryLease lease, SupportFootprintRequest request)
    {
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[1024];
        SupportFootprintResult result = footprint.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.True(result.Members > 0);
        return new($"{result.Members} {result.Witnesses} {result.AxisVerdict} {result.FootVerdict} " +
            string.Join(";", members.Take(result.Members)) + " " +
            string.Join(",", joins.Take(result.Members * result.JoinWordsPerRow)));
    }
}
