using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using FootprintLoanIdentity = KhaozEngine.Physics.Jolt.JoltPhysicsWorld.FootprintLoanIdentity;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
[Trait("Issue", "2086")]
public sealed class JoltFootprintSeamTests
{
    [Fact, Trait("Category", "Native")]
    public void FootprintObserverCopiesCompletedEvidenceFromTheRealLoan()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var owner = world.AddStatic(new CylinderShape(0.3f, 2), new(new(0, -0.25f, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6)));
        using var view = (JoltQueryView)world.CreateQueryViewExcludingStatics([]);
        using var lease = view.AcquireQueryReadLease();
        var request = Request(0, 0.1f);
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var innerMembers = new SupportFootprintMember[256];
        var innerJoins = new ulong[1024];
        FootprintLoanIdentity? outer = null, inner = null;
        JoltFootprintCompletion? outerCopy = null, innerCopy = null;
        world.ObserveFootprintForTests = new(Observe, owner);

        Assert.Equal(CapsuleFeatureStatus.Complete, Read().Status);
        Assert.NotNull(outer);
        Assert.IsNotType<JoltFootprintWorkspace>(outer);
        Assert.NotNull(inner);
        Assert.NotSame(outer, inner);
        var completed = Assert.IsType<JoltFootprintCompletion>(outerCopy);
        var nested = Assert.IsType<JoltFootprintCompletion>(innerCopy);
        Assert.Equal(completed, nested);
        var publication = Assert.IsType<JoltFootprintPublication>(completed.Publication);
        Assert.Equal(lease.GeometryGeneration, publication.Generation);
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<JoltFootprintPublication>());
        Assert.Equal(CapsuleFeatureStatus.Complete, completed.CurvedWork.FootprintStatus);
        Assert.True(completed.CurvedWork.Consumed > 0);
        Assert.True(completed.Tilted.RootCellCount > 0 || completed.Tilted.AdmissionTotalCells > 0);

        FootprintLoanIdentity? warmLoan = null, warmInner = null;
        JoltFootprintCompletion? warmCopy = null;
        SupportFootprintResult nestedWarm = default;
        bool innerActive = false;
        world.ObserveFootprintForTests = new((loan, entering, snapshot) =>
        {
            if (innerActive)
            {
                if (entering) warmInner = loan;
                return;
            }
            if (!entering)
            {
                warmCopy = snapshot;
                return;
            }

            warmLoan = loan;
            innerActive = true;
            nestedWarm = view.QuerySupportFootprint(lease, request, innerMembers, innerJoins);
            innerActive = false;
        }, owner);
        SupportFootprintResult warm = default;
        AllocationMeasurement.NoPerCallAllocation("Observed nested footprint", () => warm = Read());
        Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
        Assert.Equal(warm, nestedWarm);
        Assert.Same(outer, warmLoan);
        Assert.Same(inner, warmInner);
        Assert.Equal(completed, warmCopy);

        void Observe(FootprintLoanIdentity loan, bool entering, JoltFootprintCompletion? snapshot)
        {
            lease.AssertCurrent();
            if (!entering)
            {
                if (ReferenceEquals(loan, outer)) outerCopy = snapshot;
                else if (ReferenceEquals(loan, inner)) innerCopy = snapshot;
                return;
            }
            Assert.Null(snapshot);
            if (outer is not null) { inner = loan; return; }
            outer = loan;
            Assert.Equal(CapsuleFeatureStatus.Complete,
                view.QuerySupportFootprint(lease, request, innerMembers, innerJoins).Status);
            Assert.NotNull(innerCopy);
        }

        SupportFootprintResult Read() => view.QuerySupportFootprint(lease, request, members, joins);
    }

    [Fact, Trait("Category", "Native")]
    public void SuppliedFootprintWorkspaceReportsItsBoundedAttemptWithoutPublishing()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, 0.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var request = Request(0, 0);
        request = request with
        {
            AxisProposal = request.AxisProposal with { Distance = 0.25f },
            FootProposal = request.FootProposal with { Distance = 0.25f },
        };
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        Assert.Equal(CapsuleFeatureStatus.Complete, world.QuerySupportFootprint(lease, request, members, joins).Status);
        var sentinel = default(SupportFootprintMember) with { ElementId = -1 };
        Array.Fill(members, sentinel);
        Array.Fill(joins, ulong.MaxValue);
        const int limit = 16;
        var workspace = new FootprintLoanIdentity(limit);

        var result = world.QueryFootprintWithWorkspaceForTests(null, lease, request, members, joins,
            QueryFilter.StaticsOnly, workspace, out var completed);

        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(0, result.Members);
        Assert.All(members, value => Assert.Equal(sentinel, value));
        Assert.All(joins, value => Assert.Equal(ulong.MaxValue, value));
        Assert.Equal(limit, completed.CurvedWork.Consumed);
        Assert.Equal(limit, completed.CurvedWork.Limit);
        Assert.Equal(SupportCurvedWorkFailure.WorkLimit, completed.CurvedWork.Failure);
        Assert.Equal(result.Status, completed.CurvedWork.FootprintStatus);
        Assert.True(completed.RetainedMembers > 0);

        var clear = world.QueryFootprintWithWorkspaceForTests(null, lease, Request(10, 0), members, joins,
            QueryFilter.StaticsOnly, workspace, out var next);
        Assert.Equal(CapsuleFeatureStatus.Complete, clear.Status);
        Assert.Equal(0, next.CurvedWork.Consumed);
        Assert.Equal(SupportCurvedWorkFailure.WorkLimit, completed.CurvedWork.Failure);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ObservationOmitsAFormTheQueryDidNotAcquire(bool reference, bool mesh)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle owner = mesh
            ? world.AddStatic(new TriangleMeshShape(
                [new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1), new(1, 0, 1)],
                [0, 1, 2, 1, 3, 2]), Pose.Identity)
            : world.AddStatic(new CylinderShape(0.3f, 2), new(new(0, -0.25f, 0),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6)));
        world.AddStatic(new BoxShape(new(1, .25f, 1)), Pose.At(new(10, -.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var request = Request(0, mesh ? 0 : .1f);
        JoltFootprintCompletion? completed = null;
        world.ObserveFootprintForTests = new((_, entering, snapshot) =>
        {
            if (!entering) completed = snapshot;
        }, owner);

        if (mesh)
        {
            var (coldReference, _) = Read(request, reference: true);
            Assert.Equal(CapsuleFeatureStatus.Complete, coldReference.Status);
            Assert.Equal(2, coldReference.Members);
            Assert.Null(Assert.IsType<JoltFootprintCompletion>(completed).Publication);
        }

        var (result, captures) = Read(request, reference: false);
        if (mesh) Assert.True(captures > 0);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.NotNull(Assert.IsType<JoltFootprintCompletion>(completed).Publication);

        var (later, _) = Read(reference ? request : Request(10, 0), reference);
        Assert.Equal(CapsuleFeatureStatus.Complete, later.Status);
        Assert.True(later.Members > 0);
        Assert.Null(Assert.IsType<JoltFootprintCompletion>(completed).Publication);

        (SupportFootprintResult Result, int Captures) Read(SupportFootprintRequest query, bool reference)
        {
            int captures = 0;
            var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
            {
                if (entering && phase == ContactAllocationPhase.RepresentedSupportCapture) captures++;
            });
            try
            {
                using var evaluation = reference ? SupportReferenceEvaluation.Begin() : SupportReferenceEvaluation.Suspend();
                return (world.QuerySupportFootprint(lease, query, members, joins), captures);
            }
            finally { ContactAllocationDiagnostics.SetObserver(prior); }
        }
    }

    [Fact, Trait("Category", "Native")]
    public void NestedCaptureKeepsTheFirstPublishedFormForBothQueries()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var shape = new BoxShape(new(1, .25f, 1));
        var box = world.AddStatic(shape, Pose.At(new(0, -.25f, 0)));
        var distantBox = world.AddStatic(shape, Pose.At(new(10, -.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var request = Request(0, 0);
        var outerMembers = new SupportFootprintMember[256];
        var outerJoins = new ulong[1024];
        var nestedMembers = new SupportFootprintMember[256];
        var nestedJoins = new ulong[1024];
        JoltFootprintCompletion? outer = null, nested = null;
        bool nesting = false;
        world.ObserveFootprintForTests = new((_, entering, snapshot) =>
        {
            if (entering) return;
            if (nesting) nested = snapshot;
            else outer = snapshot;
        }, box);
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
        {
            if (!entering || phase != ContactAllocationPhase.RepresentedSupportCapture || nesting || nested.HasValue)
                return;
            nesting = true;
            try
            {
                Assert.Equal(CapsuleFeatureStatus.Complete,
                    world.QuerySupportFootprint(lease, request, nestedMembers, nestedJoins).Status);
            }
            finally { nesting = false; }
        });

        try
        {
            Assert.Equal(CapsuleFeatureStatus.Complete,
                world.QuerySupportFootprint(lease, request, outerMembers, outerJoins).Status);
        }
        finally { ContactAllocationDiagnostics.Exchange(prior); }

        var first = Assert.IsType<JoltFootprintPublication>(Assert.IsType<JoltFootprintCompletion>(nested).Publication);
        var second = Assert.IsType<JoltFootprintPublication>(Assert.IsType<JoltFootprintCompletion>(outer).Publication);
        Assert.Equal(lease.GeometryGeneration, first.Generation);
        Assert.Equal(first.PlacementVersion, second.PlacementVersion);
        Assert.Equal(first.FormIdentity, second.FormIdentity);

        world.ObserveFootprintForTests = world.ObserveFootprintForTests! with { Target = distantBox };
        Assert.Equal(CapsuleFeatureStatus.Complete,
            world.QuerySupportFootprint(lease, Request(10, 0), outerMembers, outerJoins).Status);
        var different = Assert.IsType<JoltFootprintPublication>(Assert.IsType<JoltFootprintCompletion>(outer).Publication);
        Assert.Equal(first.Generation, different.Generation);
        Assert.NotEqual(first.FormIdentity, different.FormIdentity);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowingAnIneligibleFootprintLoanReportsItsReason(bool supplied)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(1, .25f, 1)), Pose.At(new(0, -.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var request = Request(0, 0);
        var members = new SupportFootprintMember[16];
        var joins = new ulong[16];
        var suppliedLoan = new FootprintLoanIdentity(16);
        Exception? error = null;
        bool attempted = false;
        world.ObserveFootprintForTests = new((loan, entering, snapshot) =>
        {
            if (!entering || attempted) return;
            attempted = true;
            error = Record.Exception(() => world.QueryFootprintWithWorkspaceForTests(null, lease, request,
                members, joins, QueryFilter.StaticsOnly, loan, out _));
        });

        var result = supplied
            ? world.QueryFootprintWithWorkspaceForTests(null, lease, request, members, joins,
                QueryFilter.StaticsOnly, suppliedLoan, out _)
            : world.QuerySupportFootprint(lease, request, members, joins);

        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var refusal = Assert.IsType<JoltFootprintLoanException>(error);
        Assert.Equal(supplied ? JoltFootprintLoanRefusal.AlreadyBorrowed : JoltFootprintLoanRefusal.PooledWorkspace,
            refusal.Reason);
    }

    internal static SupportFootprintRequest Request(float x, float z)
    {
        const float upper = 2, lower = -2, radius = 0.2f;
        SupportFootprintProposal Proposal(float probeRadius) =>
            new(new CapsuleShape(probeRadius, 0.01f), Pose.At(new(x, upper + 0.001f + probeRadius + 0.005f, z)),
                upper - lower + 0.002f);

        return new(new(x, z), radius, lower, upper, 0.4f, 0.0001f, Proposal(0.01f), Proposal(radius));
    }
}
