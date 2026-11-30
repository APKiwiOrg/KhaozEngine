using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[CollectionDefinition("AllocSensitive", DisableParallelization = true)]
public sealed class AllocSensitiveCollection;

[Collection("AllocSensitive")]
public sealed class JoltDependentQueryAllocationTests
{
    private const float TickSeconds = 1f / 60;
    private static readonly CapsuleShape Body = new(0.4f, 1f);
    private static readonly CapsuleShape AxisProbe = new(0.01f, 0.01f);
    private static readonly CapsuleShape FootProbe = new(0.2f, 0.01f);

    [Theory]
    [InlineData(4)]
    [InlineData(64)]
    public void WarmCostRecipeDependentQueriesDoNotAllocate(int dynamicCount)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        InstallCostScene(world, dynamicCount);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];

        world.Step(TickSeconds);
        using (var warm = world.AcquireQueryReadLease())
            Assert.True(QueryAgents(world, warm, members, joins));
        world.Step(TickSeconds);

        using var lease = world.AcquireQueryReadLease();
        bool complete = false;
        long allocated = AllocationMeasurement.Measure(nameof(WarmCostRecipeDependentQueriesDoNotAllocate),
            () => complete = QueryAgents(world, lease, members, joins));

        Assert.True(complete);
        Assert.Equal(0, allocated);
    }

    private static void InstallCostScene(JoltPhysicsWorld world, int dynamicCount)
    {
        // The cost recipe's floor, curb and remote active boxes.
        var floor = new BoxShape(new(2, 0.5f, 2));
        for (int z = 0; z < 8; z++)
            for (int x = 0; x < 8; x++)
                world.AddStatic(floor, Pose.At(new(4 * x + 2, -0.5f, 4 * z + 2)));
        world.AddStatic(new BoxShape(new(0.2f, 0.13f, 5)), Pose.At(new(4.5f, 0.13f, 6)));
        var prop = new BoxShape(new(0.35f));
        var dynamic = new DynamicBodyDescription(2) { SleepThreshold = 0, LinearVelocity = new(0.1f, 0, 0) };
        for (int i = 0; i < dynamicCount; i++)
            world.AddDynamic(prop, Pose.At(new(16 + i % 8 * 0.85f, 0.5f + i / 32 * 0.73f,
                16 + i / 8 % 4 * 0.85f)), dynamic);
    }

    private static bool QueryAgents(JoltPhysicsWorld world, IPhysicsQueryLease lease,
        Span<SupportFootprintMember> members, Span<ulong> joins)
    {
        const float reachUp = 0.4f;
        const float reachDown = 0.001f;
        const float lowest = reachUp + 0.001f;
        const float distance = reachUp + reachDown + 0.002f;
        bool complete = true;
        for (int agent = 0; agent < 8; agent++)
        {
            Vector2 axis = new(2, 2 + agent);
            Vector3 centre = new(axis.X, 0.9f, axis.Y);
            var axisProposal = new SupportFootprintProposal(AxisProbe,
                Pose.At(new(axis.X, lowest + AxisProbe.Radius + AxisProbe.Length * 0.5f, axis.Y)), distance);
            var footProposal = new SupportFootprintProposal(FootProbe,
                Pose.At(new(axis.X, lowest + FootProbe.Radius + FootProbe.Length * 0.5f, axis.Y)), distance);
            var request = new SupportFootprintRequest(axis, FootProbe.Radius, -reachDown, reachUp,
                MathF.Cos(MathF.PI / 4), 0.0001f, axisProposal, footProposal);
            using (SupportCertificationJoins.Arm())
            {
                var support = world.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
                complete &= support.Status == CapsuleFeatureStatus.Complete && support.Witnesses > 0;
            }
            world.ComputePenetration(Body, Pose.At(centre), out _);
            world.SweepCapsule(Body, Pose.At(centre), Vector3.UnitX, 0.05f, out _, QueryFilter.StaticsOnly);
            complete &= world.Raycast(centre + Vector3.UnitY, -Vector3.UnitY, 4, out _, QueryFilter.StaticsOnly);
        }
        return complete;
    }
}
