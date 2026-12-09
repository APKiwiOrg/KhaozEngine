using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Trait("Issue", "2086")]
public sealed class JoltMeshFeatureReferenceTests
{
    [Fact, Trait("Category", "Native")]
    public void ReferenceMeshFeatureCapturesTheRebasedPlacementIndependently()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var mesh = world.AddStatic(new TriangleMeshShape([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ], [0, 1, 2]), Pose.Identity);
        var capsule = new CapsuleShape(.25f, .5f);
        var probe = new Vector3(.25f, .5078125f, .25f);
        var optimizedFaces = new CapsuleIncidentFace[6];
        var referenceFaces = new CapsuleIncidentFace[6];
        using (var before = world.AcquireQueryReadLease())
        {
            var original = world.QueryCapsuleFeature(before, mesh, capsule, Pose.At(probe), .01f, optimizedFaces);
            Assert.Equal(CapsuleFeatureStatus.Complete, original.Status);
            Assert.Equal(0, original.GeometryPoint.Y);
        }

        var origin = new Vector3(0, 2, 0);
        world.Rebase(origin);
        using var lease = world.AcquireQueryReadLease();
        var placedProbe = Pose.At(probe - origin);
        var optimized = world.QueryCapsuleFeature(lease, mesh, capsule, placedProbe, .01f, optimizedFaces);
        Assert.Equal(CapsuleFeatureStatus.Complete, optimized.Status);
        Assert.Equal(-2, optimized.GeometryPoint.Y);
        bool captured = false;
        var prior = ContactAllocationDiagnostics.Exchange((phase, entering) =>
            captured |= entering && phase == ContactAllocationPhase.RepresentedSupportCapture);
        CapsuleFeatureResult reference;
        try
        {
            using var uncached = SupportReferenceEvaluation.Begin();
            reference = world.QueryCapsuleFeature(lease, mesh, capsule, placedProbe, .01f, referenceFaces);
        }
        finally { ContactAllocationDiagnostics.Exchange(prior); }

        Assert.True(captured);
        Assert.Equal(optimized, reference);
        Assert.Equal(optimizedFaces, referenceFaces);
    }
}
