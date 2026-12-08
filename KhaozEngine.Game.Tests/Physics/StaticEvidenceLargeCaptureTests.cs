using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class StaticEvidenceLargeCaptureTests
{
    [Fact]
    [Trait("Issue", "1697")]
    public void CompleteCaptureRetainsEveryOverlappingStaticAndTheLastNonstandableFace()
    {
        const int boxes = 4096, required = boxes * 6 + 1;
        using IPhysicsWorld world = PhysicsBackendWorlds.DefaultIsCandidate
            ? JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero, BodyCapacity = boxes + 1 })
            : PhysicsBackendWorlds.Create(PhysicsBackend.Bepu, Vector3.Zero);
        var handles = new List<StaticHandle>();
        for (int i = 0; i < boxes; i++) handles.Add(world.AddStatic(new BoxShape(new(0.25f)), Pose.Identity));
        var last = world.AddStatic(new TriangleMeshShape([new(0, -3, -0.5f), new(0, 3, -0.5f), new(0, 3, 0.5f)], [0, 1, 2]), Pose.Identity);
        handles.Add(last);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var faces = new List<(int Static, int Leaf, int Feature)>();
        bool lastNonstandable = false;
        var complete = ((IPhysicsStaticEvidence)world).CaptureStaticEvidence(lease, new(-1, -5, -1), new(1, 5, 1), required, Visit);
        Assert.Equal(PhysicsEvidenceStatus.Complete, complete);
        Assert.Equal(required, faces.Count);
        Assert.Equal(required, faces.Distinct().Count());
        Assert.Equal(handles.Select(h => h.Value).Order().ToArray(), faces.Select(f => f.Static).Distinct().ToArray());
        Assert.Equal(faces.Order().ToArray(), faces.ToArray());
        Assert.True(lastNonstandable);

        faces.Clear();
        var shortBudget = ((IPhysicsStaticEvidence)world).CaptureStaticEvidence(lease, new(-1, -5, -1), new(1, 5, 1), required - 1, Visit);
        Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, shortBudget);
        if (world is JoltPhysicsWorld)
            Assert.Empty(faces);
        else
            Assert.Equal(required - 1, faces.Count);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            lease.AssertCurrent();
            faces.Add((face.Static.Value, face.Leaf, face.Feature));
            if (face.Static == last)
            {
                Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
                Assert.Equal(3, points.Length);
                lastNonstandable = points[0].X == points[1].X && points[1].X == points[2].X;
            }
            return true;
        }
    }
}
