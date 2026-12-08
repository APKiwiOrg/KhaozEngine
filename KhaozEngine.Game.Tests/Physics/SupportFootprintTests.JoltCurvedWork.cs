using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Tests.Locomotion.Contacts;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void JoltFootSupportFindRefusesAWorkLimitedFootprint()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        var sphere = world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.125f, 0)));
        var query = new FootSupportQuery(Vector2.Zero, 0, 0.2f, 0.4f, 0.4f, 0.4f);
        using var lease = world.AcquireQueryReadLease();
        var control = FootSupport.Find(null, world, lease, query);
        Assert.Equal(SupportStatus.Walkable, control.Status);
        Assert.Equal(sphere, control.Static);

        const int limit = 128;
        using var bounded = new BoundedJoltFootprint(world, limit);
        var sample = FootSupport.Find(null, bounded, lease, query);

        Assert.Equal(CapsuleFeatureStatus.Unsupported, bounded.Work.FootprintStatus);
        Assert.Equal(SupportCurvedWorkFailure.WorkLimit, bounded.Work.Failure);
        Assert.Equal(limit, bounded.Work.Consumed);
        Assert.Equal(limit, bounded.Work.Limit);
        Assert.Equal(SupportStatus.Refused, sample.Status);
    }

    sealed class BoundedJoltFootprint(JoltPhysicsWorld world, int limit) : FeaturelessWorld(world), IPhysicsSupportFootprint
    {
        readonly JoltPhysicsWorld.FootprintLoanIdentity _workspace = new(limit);
        internal SupportCurvedWorkObservation Work { get; private set; }

        public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
            Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default)
        {
            var result = world.QueryFootprintWithWorkspaceForTests(null, lease, request, members, joins, filter,
                _workspace, out var completion);
            Work = completion.CurvedWork;
            return result;
        }

        public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
            world.AssertFootprintCurrent(result, lease);
    }

    static void JoltCurvedWorkRefusesBeforePublishingEitherSpan(bool diagnostics)
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        world.AddStatic(new CylinderShape(0.3f, 2),
            new(new(0, -0.25f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6)));
        var request = Request(z: 0.1f, lower: -2, upper: 2, cosine: 0.4f);
        request = request with
        {
            AxisProposal = request.AxisProposal with { Distance = 0.25f },
            FootProposal = request.FootProposal with { Distance = 0.25f },
        };
        var members = MemberSentinels(260);
        var memberSentinels = members.ToArray();
        var joins = Enumerable.Repeat(73UL, 1300).ToArray();
        var joinSentinels = joins.ToArray();
        const int limit = 32;
        var firstLoan = new JoltPhysicsWorld.FootprintLoanIdentity(limit);
        var secondLoan = new JoltPhysicsWorld.FootprintLoanIdentity(limit);
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(diagnostics));
        try
        {
            var first = ReadBounded(firstLoan);
            var second = ReadBounded(secondLoan);
            Assert.Equal(first.CurvedWork, second.CurvedWork);
            Assert.Equal(first.RetainedMembers, second.RetainedMembers);
            Assert.Equal(first.Tilted, second.Tilted);

            using var lease = world.AcquireQueryReadLease();
            var clear = world.QueryFootprintWithWorkspaceForTests(null, lease, Request(x: 10), members, joins,
                QueryFilter.StaticsOnly, secondLoan, out var next);
            Assert.Equal(CapsuleFeatureStatus.Complete, clear.Status);
            Assert.Equal(0, next.CurvedWork.Consumed);
            Assert.Equal(limit, second.CurvedWork.Consumed);
            Assert.Equal(CapsuleFeatureStatus.Complete,
                world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly).Status);
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }

        JoltFootprintCompletion ReadBounded(JoltPhysicsWorld.FootprintLoanIdentity loan)
        {
            using var lease = world.AcquireQueryReadLease();
            var refused = world.QueryFootprintWithWorkspaceForTests(null, lease, request, members, joins,
                QueryFilter.StaticsOnly, loan, out var completed);
            Assert.Equal(CapsuleFeatureStatus.Unsupported, refused.Status);
            Assert.Equal(0, refused.Members);
            Assert.Equal(0, refused.Witnesses);
            Assert.Equal(memberSentinels, members);
            Assert.Equal(joinSentinels, joins);
            Assert.True(completed.RetainedMembers > 0);
            Assert.Equal(SupportCurvedWorkFailure.WorkLimit, completed.CurvedWork.Failure);
            Assert.Equal(limit, completed.CurvedWork.Consumed);
            Assert.Equal(limit, completed.CurvedWork.Limit);
            Assert.Equal(refused.Status, completed.CurvedWork.FootprintStatus);
            return completed;
        }
    }

    static void JoltCurvedWorkObserverRestoresNestedScopes()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
        using var lease = world.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var nestedMembers = new SupportFootprintMember[256];
        var nestedJoins = new ulong[1024];
        JoltFootprintCompletion? outer = null, inner = null;
        var request = Request();
        var nestedObserver = new JoltFootprintObserver((_, entering, completion) =>
        {
            if (!entering) inner = completion;
        });
        var observer = new JoltFootprintObserver((_, entering, completion) =>
        {
            if (entering) return;
            outer = completion;
            var enclosing = world.ObserveFootprintForTests;
            world.ObserveFootprintForTests = nestedObserver;
            try
            {
                Assert.Equal(CapsuleFeatureStatus.Complete,
                    world.QuerySupportFootprint(lease, request, nestedMembers, nestedJoins).Status);
            }
            finally { world.ObserveFootprintForTests = enclosing; }
        });
        world.ObserveFootprintForTests = observer;
        var result = world.QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var observed = Assert.IsType<JoltFootprintCompletion>(outer);
        Assert.Equal(observed, inner);
        Assert.True(observed.CurvedWork.Consumed > 0);
        Assert.Same(observer, world.ObserveFootprintForTests);
        Assert.Equal(members.Take(result.Members), nestedMembers.Take(result.Members));
        Assert.Equal(joins.Take(result.Members * result.JoinWordsPerRow),
            nestedJoins.Take(result.Members * result.JoinWordsPerRow));

        world.ObserveFootprintForTests = nestedObserver;
        world.QuerySupportFootprint(lease, request, members, joins);
        long bytes = AllocationMeasurement.Measure(nameof(JoltCurvedWorkObserverRestoresNestedScopes), () =>
            world.QuerySupportFootprint(lease, request, members, joins));
        Assert.Equal(0, bytes);
        Assert.Equal(observed, inner);
    }

    static void JoltCurvedWorkConcurrentObserversStayIndependent()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new SphereShape(0.25f), Pose.At(new(0, -0.25f, 0)));
        using var barrier = new Barrier(2);
        using var reader = new ThreadLocal<int>();
        var loans = new JoltPhysicsWorld.FootprintLoanIdentity?[2];
        var completions = new JoltFootprintCompletion?[2];
        world.ObserveFootprintForTests = new((loan, entering, completion) =>
        {
            int slot = reader.Value;
            if (entering)
            {
                loans[slot] = loan;
                BoundedThread.Arrive(barrier);
            }
            else completions[slot] = completion;
        });

        var threads = Enumerable.Range(0, 2).Select(index => BoundedThread.Start(() =>
        {
            reader.Value = index;
            using var lease = world.AcquireQueryReadLease();
            var result = world.QuerySupportFootprint(lease, index == 0 ? Request() : Request(x: 10),
                new SupportFootprintMember[256], new ulong[1024]);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        })).ToArray();
        foreach (var thread in threads) thread.Join();

        Assert.NotNull(loans[0]);
        Assert.NotNull(loans[1]);
        Assert.NotSame(loans[0], loans[1]);
        var near = Assert.IsType<JoltFootprintCompletion>(completions[0]).CurvedWork;
        var distant = Assert.IsType<JoltFootprintCompletion>(completions[1]).CurvedWork;
        Assert.True(near.Consumed > 0);
        Assert.Equal(near.Consumed, SupportCurvedWorkTests.Sum(near));
        Assert.Equal(0, distant.Consumed);
        Assert.All(new[] { near, distant }, work =>
        {
            Assert.Equal(CapsuleFeatureStatus.Complete, work.FootprintStatus);
            Assert.Equal(SupportCurvedWorkFailure.None, work.Failure);
        });
    }
}
