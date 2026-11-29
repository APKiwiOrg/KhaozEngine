using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class SupportDecisionOracleTests
{
    [Fact]
    public void CompleteCurvedEvidenceMustPublishTheTangentInReach()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        var owner = world.AddStatic(new SphereShape(0.5f), Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var pose = Pose.At(new(0, 0.625f, 0));
        var question = new SupportEquivalenceQueryAnchor("sphere", pose, 0.125f, 0, 0.0001f,
            Vector2.Zero, 0.8f, 0.5f, null, "");
        var result = SupportNeighborhoodResult.Completed(world, read, 0);
        var tangent = new OracleTangent(owner, 0, OracleSurface.Round, default, new(0, 1, 0), 0.5, 0);
        var audited = SupportDecisionOracle.Curved(question, [tangent], world, read, result, [], []);

        Assert.NotNull(audited.NumericFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CertifiedLowerBoundIncludesBandEdge(bool curved)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        PhysicsShape shape = curved ? new SphereShape(0.5f) : new BoxShape(new(0.5f));
        var owner = world.AddStatic(shape, Pose.At(new(curved ? 0 : -0.5f, 0, 0)));
        using var read = world.AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape);
        var q = new SupportEquivalenceQueryAnchor("band edge", Pose.At(new(float.ScaleB(1, curved ? -26 : -30), 0.6328125f, 0)),
            0.125f, 0, 0.0078125f, default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[curved ? 1 : 2];
        var joins = new ulong[elements.Length];
        var result = world.QuerySupportNeighborhood(read, new(q.Radius, 0), q.Pose, q.Band, elements, joins);
        Assert.Equal(elements.Length, result.Elements);
        Assert.All(elements, element => Assert.InRange(q.Band, element.SeparationLower, element.SeparationUpper));
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, world, read, result, elements, joins).NumericFailure);
        var shortResult = world.QuerySupportNeighborhood(read, new(q.Radius, 0), q.Pose, q.Band, [], []);
        Assert.Equal(result.Elements, shortResult.RequiredElements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, world, read, shortResult, [], []).NumericFailure);
    }

    [Theory]
    [InlineData(true, "authored")]
    [InlineData(false, "authored")]
    [InlineData(true, "nan")]
    [InlineData(false, "nan")]
    [InlineData(true, "owner")]
    [InlineData(false, "owner")]
    [InlineData(true, "duplicate")]
    [InlineData(false, "duplicate")]
    [InlineData(true, "outside")]
    [InlineData(false, "outside")]
    [InlineData(false, "back")]
    public void RejectsInvalidNeighborhoodMember(bool curved, string fault)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        PhysicsShape shape = curved ? new SphereShape(0.5f) : new BoxShape(new(0.5f));
        var owner = world.AddStatic(shape, Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape);
        var q = new SupportEquivalenceQueryAnchor("member", Pose.At(new(0, 0.625f, 0)), 0.125f,
            0, 0.0001f, default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[1];
        var joins = new ulong[1];
        var result = world.QuerySupportNeighborhood(read, new(q.Radius, 0), q.Pose, q.Band, elements, joins);
        Assert.Equal(1, result.Elements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, world, read, result, elements, joins).NumericFailure);
        switch (fault)
        {
            case "authored": elements[0] = elements[0] with { AuthoredElement = 99 }; break;
            case "nan": elements[0] = elements[0] with { SeparationLower = double.NaN }; break;
            case "owner": elements[0] = elements[0] with { Static = new(owner.Value + 1) }; break;
            case "duplicate":
                result = SupportNeighborhoodResult.Completed(world, read, 2);
                elements = [elements[0], elements[0]];
                joins = curved ? [0, 0] : [2, 1];
                break;
            case "outside":
                q = q with { Pose = Pose.At(new(0, 1.625f, 0)) };
                elements[0] = elements[0] with { SeparationLower = 1, SeparationUpper = 1 };
                break;
            case "back": q = q with { Pose = Pose.At(new(0, 0.375f, 0)) }; break;
        }
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, scene, world, read, result, elements, joins).NumericFailure);
    }

    [Theory]
    [InlineData("authoredFeature", false)]
    [InlineData("authoredFace", false)]
    [InlineData("slot", false)]
    [InlineData("slot", true)]
    [InlineData("kind", false)]
    [InlineData("kind", true)]
    [InlineData("capacity", false)]
    public void ClosestFeatureMustIdentifyTheRepresentedMinimum(string fault, bool vertex)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        var box = new BoxShape(Vector3.One);
        var owner = world.AddStatic(box, Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, box);
        var point = vertex ? new Vector3(1.0625f, 1.125f, 1.125f) : new Vector3(1.09375f, 1.125f, 0);
        var q = new SupportEquivalenceQueryAnchor("feature", Pose.At(point), vertex ? 0.1875f : 0.15625f,
            0, 0.0001f, default, 0.8f, 0.5f, owner.Value, "");
        var incident = new CapsuleIncidentFace[256];
        var original = world.QueryCapsuleFeature(read, owner, new(q.Radius, 0), q.Pose, q.Band, incident);
        Assert.Equal(CapsuleFeatureStatus.Complete, original.Status);
        incident = incident.Take(original.Written).ToArray();
        Assert.Null(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, original, incident).NumericFailure);
        var kind = fault == "kind" ? (vertex ? CapsuleFeatureKind.ConvexCrease : CapsuleFeatureKind.Vertex) : original.Kind;
        incident = incident.Select(row => row with { Incidence = kind }).ToArray();
        var invalid = CapsuleFeatureResult.Completed(world, read, owner, 0, original.FeatureId + (fault == "slot" ? 1 : 0),
            kind, original.AxisPoint, original.GeometryPoint, original.SeparationNormal, original.SeparationLower,
            original.SeparationUpper, original.PositionErrorMetres, original.NormalError, incident);
        if (fault == "authoredFeature") invalid = original with { AuthoredFeature = 99 };
        if (fault == "authoredFace") incident[0] = incident[0] with { AuthoredFace = 99 };
        if (fault == "capacity")
        {
            var shortBuffer = Array.Empty<CapsuleIncidentFace>();
            var shortResult = world.QueryCapsuleFeature(read, owner, new(q.Radius, 0), q.Pose, q.Band, shortBuffer);
            Assert.Equal(original.Written, shortResult.RequiredCapacity);
            Assert.Null(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, shortResult, shortBuffer).NumericFailure);
            invalid = CapsuleFeatureResult.Refused(CapsuleFeatureStatus.CapacityExceeded, 42);
            incident = Enumerable.Repeat(new CapsuleIncidentFace(-1, default, 0, default), 256).ToArray();
        }
        Assert.NotNull(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, invalid, incident).NumericFailure);
    }
}
