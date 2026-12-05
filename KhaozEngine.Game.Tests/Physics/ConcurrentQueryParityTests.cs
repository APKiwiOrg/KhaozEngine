using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

/// <summary>Simultaneous readers on one physics world must reproduce the serial answers exactly.</summary>
public sealed class ConcurrentQueryParityTests
{
    const int Readers = 3;
    static readonly CapsuleShape Capsule = new(0.3f, 0.9f);
    static readonly Vector2[] FootprintAxes = [Vector2.Zero, new(0, 12), new(0.15f, 12.1f)];

    [Fact]
    public void SimultaneousReadersReproduceSerialRaySweepPenetrationContactAndSupportResults()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle hull = Install(world);
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([hull]);
        AssertConcurrentResults(world, index => index % 2 == 0 ? world : view);
    }

    [Fact]
    public void SelectedViewReadersReproduceSerialProofsUnderTheirOwnLeases()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle hull = Install(world);
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([hull]);
        Assert.False(view.Raycast(new(-5f, 1f, 0f), -Vector3.UnitX, 8f, out _));
        AssertConcurrentResults(view, _ => view, distinctFootprints: true);
    }

    static void AssertConcurrentResults(IPhysicsWorld leaseIssuer, Func<int, IPhysicsWorld> receiver, bool distinctFootprints = false)
    {
        var queries = Enumerable.Range(0, distinctFootprints ? Readers : 1).Select(Queries).ToArray();
        var source = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(leaseIssuer);
        string[][] serial;
        using (IPhysicsQueryLease lease = source.AcquireQueryReadLease())
            serial = queries.Select(reads => reads.Select((query, index) => query(receiver(index), lease)).ToArray()).ToArray();
        Assert.Contains(serial[0], s => s.Contains("Mesh contacts True", StringComparison.Ordinal));
        if (distinctFootprints)
        {
            for (int query = serial[0].Length - FootprintAxes.Length; query < serial[0].Length; query++)
                Assert.Equal(Readers, serial.Select(row => row[query]).Distinct().Count());
        }

        var results = new string[Readers][];
        using var barrier = new Barrier(Readers);
        var threads = new BoundedThread[Readers];
        for (int reader = 0; reader < Readers; reader++)
        {
            int slot = reader;
            threads[slot] = BoundedThread.Start(() =>
            {
                using IPhysicsQueryLease lease = source.AcquireQueryReadLease();
                var reads = queries[distinctFootprints ? slot : 0];
                var answers = new string[reads.Length];
                for (int i = 0; i < reads.Length; i++)
                {
                    // Every reader holds its lease and starts each query together with the others.
                    BoundedThread.Arrive(barrier);
                    answers[i] = reads[i](receiver(i), lease);
                }
                results[slot] = answers;
            });
        }
        BoundedThread.JoinAll(null, threads);
        for (int slot = 0; slot < Readers; slot++) Assert.Equal(serial[distinctFootprints ? slot : 0], results[slot]);
    }

    static StaticHandle Install(IPhysicsWorld world)
    {
        // A two-triangle floor whose diagonal seam exercises Bepu's mesh boundary smoothing.
        Vector3[] floor = [new(-4f, 0f, -4f), new(-4f, 0f, 4f), new(4f, 0f, 4f), new(4f, 0f, -4f)];
        world.AddStatic(new TriangleMeshShape(floor, [0, 2, 1, 0, 3, 2]), Pose.Identity);
        BoxShape cube = new(new Vector3(0.5f));
        world.AddStatic(new CompoundShape([new CompoundChild(cube, Pose.Identity),
            new CompoundChild(cube, Pose.At(new Vector3(0f, 1f, 0f)))]), Pose.At(new Vector3(8f, 1f, 0f)));
        world.AddStatic(new BoxShape(new Vector3(1f, 0.5f, 1f)), Pose.At(new Vector3(0f, -0.5f, 12f)));
        world.AddStatic(new BoxShape(new Vector3(0.5f)), Pose.At(new Vector3(0f, 1f, 20f)));
        return world.AddStatic(new ConvexHullShape(
        [
            new(-8.5f, 0.5f, -0.5f), new(-7.5f, 0.5f, -0.5f), new(-8.5f, 1.5f, -0.5f), new(-7.5f, 1.5f, -0.5f),
            new(-8.5f, 0.5f, 0.5f), new(-7.5f, 0.5f, 0.5f), new(-8.5f, 1.5f, 0.5f), new(-7.5f, 1.5f, 0.5f),
        ]), Pose.Identity);
    }

    static Func<IPhysicsWorld, IPhysicsQueryLease, string>[] Queries(int slot)
    {
        return
        [
            (world, _) => Ray(world, new(0.5f, 3f, 0.5f), -Vector3.UnitY),
            (world, _) => Ray(world, new(5f, 1.2f, 0f), Vector3.UnitX),
            (world, _) => Ray(world, new(-5f, 1f, 0f), -Vector3.UnitX),
            (world, _) => Sweep(world, new(1f, 3f, 1f), -Vector3.UnitY),
            (world, _) => Sweep(world, new(5f, 1.4f, 0f), Vector3.UnitX),
            (world, _) => Sweep(world, new(-5f, 1f, 0f), -Vector3.UnitX),
            (world, _) => Penetration(world, new(7.6f, 1.2f, 0f)),
            (world, _) => Penetration(world, new(-7.6f, 1f, 0f)),
            (world, _) => Penetration(world, new(1f, 0.7f, 1f)),
            (world, _) => Contacts(world, "Mesh", new(0.02f, 0.751f, 0f)),
            (world, _) => Contacts(world, "Compound", new(7.25f, 1.2f, 0f)),
            (world, _) => Certified(world, new(0f, 1f, 17f), new(0f, 0f, 4f)),
            (world, lease) => Neighborhood(world, lease, new(0f, 0.751f, 12f)),
            ReadFootprint(0),
            ReadFootprint(1),
            ReadFootprint(2),
        ];

        Func<IPhysicsWorld, IPhysicsQueryLease, string> ReadFootprint(int offset)
        {
            Vector2 axis = FootprintAxes[(slot + offset) % FootprintAxes.Length];
            return (world, lease) => Footprint(world, lease, axis.X, axis.Y);
        }
    }

    static string Ray(IPhysicsWorld world, Vector3 origin, Vector3 direction) =>
        $"Ray {world.Raycast(origin, direction, 8f, out RayHit hit)} {hit}";

    static string Sweep(IPhysicsWorld world, Vector3 origin, Vector3 direction) =>
        $"Sweep {world.SweepCapsule(Capsule, Pose.At(origin), direction, 6f, out SweepHit hit)} {hit}";

    static string Penetration(IPhysicsWorld world, Vector3 position) =>
        $"Penetration {world.ComputePenetration(Capsule, Pose.At(position), out Vector3 mtv)} {mtv}";

    static string Contacts(IPhysicsWorld world, string label, Vector3 position)
    {
        var destination = new CapsuleContact[64];
        CapsuleContactResult result = Assert.IsAssignableFrom<IPhysicsCapsuleContacts>(world)
            .QueryCapsuleContacts(Capsule, Pose.At(position), 0.05f, destination);
        return $"{label} contacts {result.Complete && result.Written > 0} {result} " +
            string.Join(";", destination.Take(result.Written));
    }

    static string Certified(IPhysicsWorld world, Vector3 position, Vector3 displacement) =>
        $"Certified {Assert.IsAssignableFrom<IPhysicsCapsuleSweep>(world).SweepCapsuleCertified(Capsule, Pose.At(position), displacement)}";

    static string Footprint(IPhysicsWorld world, IPhysicsQueryLease lease, float x, float z)
    {
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[1024];
        SupportFootprintResult result = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world)
            .QuerySupportFootprint(lease, SupportFootprintTests.Request(x, z), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Same(world, result.QueryWorld);
        Assert.Same(lease, result.Lease);
        Assert.True(result.Members > 0);
        return $"Footprint {result.Status} {result.Members} {result.Witnesses} {result.AxisVerdict} {result.FootVerdict} " +
            string.Join(";", members.Take(result.Members)) + " " +
            string.Join(",", joins.Take(result.Members * result.JoinWordsPerRow));
    }

    static string Neighborhood(IPhysicsWorld world, IPhysicsQueryLease lease, Vector3 position)
    {
        var elements = new SupportElement[64];
        var joins = new ulong[64];
        SupportNeighborhoodResult result = Assert.IsAssignableFrom<IPhysicsSupportNeighborhood>(world)
            .QuerySupportNeighborhood(lease, Capsule, Pose.At(position), 0.01f, elements, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Same(world, result.QueryWorld);
        Assert.Same(lease, result.Lease);
        return $"Neighborhood {result.Status} {result.Elements} " + string.Join(";", elements.Take(result.Elements)) +
            " " + string.Join(",", joins.Take(result.Elements * result.JoinWordsPerRow));
    }
}
