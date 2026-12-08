using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
public sealed class JoltAdapterSeamTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData("registration")]
    [InlineData("generation")]
    [InlineData("inward bound")]
    [InlineData("triangle identity")]
    public unsafe void ARefusedStaticPublicationCanBeReplacedWithAuthenticatedEvidence(string fault)
    {
        bool inject = false;
        StaticHandle target = default;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default, Intercept);
        var floor = new TriangleMeshShape([new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)], [0, 2, 1]);
        target = world.AddStatic(floor, Pose.Identity);
        world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0)));
        long generation = world.StaticGeometryGeneration;

        Assert.Equal((PhysicsEvidenceStatus.Complete, target), Capture());
        inject = true;
        world.InvalidateProofCaptureForTests();
        Assert.Equal((PhysicsEvidenceStatus.Unresolved, default), Capture());

        inject = false;
        world.InvalidateProofCaptureForTests();
        Assert.Equal((PhysicsEvidenceStatus.Complete, target), Capture());
        Assert.Equal(generation, world.StaticGeometryGeneration);

        (PhysicsEvidenceStatus, StaticHandle) Capture()
        {
            StaticHandle captured = default;
            using var read = world.AcquireQueryReadLease();
            var status = world.CaptureStaticEvidence(read, new(-3), new(3), 1,
                (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
                {
                    Assert.Equal(3, vertices.Length);
                    captured = face.Static;
                    return true;
                });
            return (status, captured);
        }

        int Intercept(bool shape, uint kind, void* payload, int status, ref khaoz_counts counts)
        {
            if (!inject || payload == null || status != 0) return status;
            if (shape && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_TRIANGLE && fault == "triangle identity")
                ((khaoz_geometry_triangle*)payload)->feature_id++;
            if (shape || kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE) return status;
            var rows = new Span<khaoz_leaf_evidence>(payload, checked((int)counts.written));
            foreach (ref var evidence in rows)
            {
                ref var row = ref evidence.bounds;
                if (row.logical_id != (ulong)target.Value || row.leaf_id != 0) continue;
                if (fault == "registration") row.shape = 0;
                if (fault == "generation") row.generation--;
                if (fault == "inward bound") row.minimum.x = row.pose.position.x;
            }
            return status;
        }
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2086")]
    public void ReentrantSweepUsesPrivateScratchAndReturnsItsWarmLoan()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), new Pose(Vector3.Zero, new Quaternion(0, 0, 1, 0)));
        var capsule = new CapsuleShape(0.25f, 0.5f);
        Assert.Equal(CapsuleSweepStatus.Hit, Read().Status);

        var active = new HashSet<object>();
        object? outer = null;
        object? nested = null;
        bool recovering = false;
        world.ObserveSweepScratchForTests = (loan, entering) =>
        {
            if (!entering)
            {
                Assert.True(active.Remove(loan));
                return;
            }
            Assert.True(active.Add(loan));
            if (recovering) Assert.Same(outer, loan);
            else if (outer is null)
            {
                outer = loan;
                Assert.Equal(CapsuleSweepStatus.Hit, Read().Status);
                Assert.NotNull(nested);
                Assert.Contains(outer, active);
                Assert.DoesNotContain(nested, active);
                throw new ScratchObserverException();
            }
            else nested = loan;
        };

        Assert.Throws<ScratchObserverException>(() => Read());
        Assert.Empty(active);
        recovering = true;
        Assert.Equal(CapsuleSweepStatus.Hit, Read().Status);
        Assert.Empty(active);

        object? entered = null, released = null;
        world.ObserveSweepScratchForTests = (loan, entering) =>
        {
            if (entering) entered = loan;
            else released = loan;
        };
        using var view = world.CreateQueryViewExcludingStatics([]);
        var receiver = (IPhysicsCapsuleGeometryQueries)view;
        var refused = receiver.SweepCapsuleCertified(capsule,
            new Pose(new(0, 2, 0), new Quaternion(0, 0, 1, 0)), new(0, -2, 0), QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleSweepStatus.Unresolved, refused.Status);
        Assert.Same(outer, entered);
        Assert.Same(entered, released);

        entered = released = null;
        CapsuleSweepResult warm = default;
        AllocationMeasurement.NoPerCallAllocation("Observed certified sweep", () =>
            warm = receiver.SweepCapsuleCertified(capsule, Pose.At(new(0, 2, 0)), new(0, -2, 0), QueryFilter.StaticsOnly));
        Assert.Equal(CapsuleSweepStatus.Hit, warm.Status);
        Assert.Same(outer, entered);
        Assert.Same(entered, released);

        CapsuleSweepResult Read() => world.SweepCapsuleCertified(capsule, Pose.At(new(0, 2, 0)),
            new(0, -2, 0), QueryFilter.StaticsOnly);
    }

    [Fact(Timeout = 120_000), Trait("Category", "Native")]
    [Trait("Issue", "2086")]
    public async Task ConcurrentWorldAndViewSweepsHavePrivateScratch()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(0.5f)), new Pose(Vector3.Zero, new Quaternion(0, 0, 1, 0)));
        using var view = world.CreateQueryViewExcludingStatics([]);
        using var rendezvous = new Barrier(2);
        var loans = new object[2];
        int admitted = 0;
        world.ObserveSweepScratchForTests = (loan, entering) =>
        {
            if (!entering) return;
            loans[Interlocked.Increment(ref admitted) - 1] = loan;
            rendezvous.SignalAndWait();
        };

        Task<CapsuleSweepResult> ownerRead = Start(world);
        Task<CapsuleSweepResult> viewRead = Start((IPhysicsCapsuleGeometryQueries)view);
        CapsuleSweepResult[] results = await Task.WhenAll(ownerRead, viewRead);
        Assert.All(results, result => Assert.Equal(CapsuleSweepStatus.Hit, result.Status));
        Assert.NotSame(loans[0], loans[1]);

        static Task<CapsuleSweepResult> Start(IPhysicsCapsuleGeometryQueries receiver) =>
            Task.Factory.StartNew(() => receiver.SweepCapsuleCertified(new CapsuleShape(0.25f, 0.5f),
                Pose.At(new(0, 2, 0)), new(0, -2, 0), QueryFilter.StaticsOnly), TaskCreationOptions.LongRunning);
    }

    private sealed class ScratchObserverException : Exception;
}
