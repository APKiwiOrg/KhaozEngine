using System;

using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class SupportNeighborhoodMeshIndexBudgetTests
{
    [Fact, Trait("Category", "Native")]
    public void AggregateMeshIndexBudgetRefusesWithColdAndWarmIndexes()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        StaticHandle floor = world.AddStatic(new BoxShape(new(1, 0.25f, 1)), Pose.At(new(0, -0.25f, 0)));
        StaticHandle first = world.AddStatic(DistantGroups(0), Pose.Identity);
        StaticHandle second = world.AddStatic(DistantGroups(0.125f), Pose.Identity);
        using var firstView = world.CreateQueryViewExcludingStatics([second]);
        using var secondView = world.CreateQueryViewExcludingStatics([first]);
        using var lease = world.AcquireQueryReadLease();
        var probe = new CapsuleShape(0.25f, 0);
        var pose = Pose.At(new(0, 0.25f, 0));
        var elements = new SupportElement[2];
        var joins = new ulong[2];
        var sentinel = new SupportElement(new StaticHandle(900), SupportElementKind.Tangent, 77,
            Vector3.UnitX, 0.125f, Vector3.UnitZ, 0.25f, -9, 9);
        const ulong joinSentinel = 0xA5A5_0000_0000_0000UL;

        SetSentinels();
        AssertRefused(Read(world));

        ProveIndividualMesh(firstView);
        ProveIndividualMesh(secondView);
        SetSentinels();
        SupportNeighborhoodResult warm = default;
        AllocationMeasurement.NoPerCallAllocation(nameof(AggregateMeshIndexBudgetRefusesWithColdAndWarmIndexes),
            () => warm = Read(world));
        AssertRefused(warm);

        SupportNeighborhoodResult Read(IPhysicsSupportNeighborhood query) =>
            query.QuerySupportNeighborhood(lease, probe, pose, 0.0078125f, elements, joins, QueryFilter.StaticsOnly);

        void ProveIndividualMesh(IPhysicsWorldQueryView view)
        {
            var query = Assert.IsAssignableFrom<IPhysicsSupportNeighborhood>(view);
            var result = Read(query);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(floor, Assert.Single(elements[..result.Elements]).Static);
        }

        void SetSentinels()
        {
            elements.AsSpan().Fill(sentinel);
            joins.AsSpan().Fill(joinSentinel);
        }

        void AssertRefused(SupportNeighborhoodResult result)
        {
            Assert.Equal(CapsuleFeatureStatus.Unresolved, result.Status);
            Assert.Equal(0, result.Elements);
            Assert.Equal(0, result.RequiredElements);
            Assert.Equal(0, result.JoinWordsPerRow);
            Assert.Null(result.Lease);
            Assert.Equal([sentinel, sentinel], elements);
            Assert.Equal([joinSentinel, joinSentinel], joins);
        }
    }

    static TriangleMeshShape DistantGroups(float zOffset)
    {
        const int trianglesPerGroup = 16_385;
        var vertices = new Vector3[6 * trianglesPerGroup];
        for (int i = 0; i < 2 * trianglesPerGroup; i++)
        {
            int cell = i % trianglesPerGroup;
            float x = (i < trianglesPerGroup ? -8 : 8) + (cell % 129) / 128f;
            float z = (cell / 129) / 128f - 0.5f + zOffset;
            var corner = new Vector3(x, 0, z);
            vertices[3 * i] = corner;
            vertices[3 * i + 1] = corner + Vector3.UnitX / 16;
            vertices[3 * i + 2] = corner + Vector3.UnitZ / 16;
        }
        return new(vertices, [.. Enumerable.Range(0, vertices.Length)]);
    }
}
