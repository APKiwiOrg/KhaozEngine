using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class SupportDecisionOracleTests
{
    [Fact]
    public void CompleteCurvedEvidenceMustPublishTheTangentInReach()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var owner = world.AddStatic(new SphereShape(0.5f), Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var pose = Pose.At(new(0, 0.625f, 0));
        var question = new SupportEquivalenceQueryAnchor("sphere", pose, 0.125f, 0, 0.0001f,
            Vector2.Zero, 0.8f, 0.5f, null, "");
        var result = SupportNeighborhoodResult.Completed(world, read, 0);
        var tangent = new OracleTangent(owner, 0, OracleSurface.Round, default, new(0, 1, 0), 0.5, 0);
        var audited = SupportDecisionOracle.Curved(question, [tangent], (IPhysicsSupportNeighborhood)world, read, result, [], []);

        Assert.NotNull(audited.NumericFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CertifiedLowerBoundIncludesBandEdge(bool curved)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        PhysicsShape shape = curved ? new SphereShape(0.5f) : new BoxShape(new(0.5f));
        var owner = world.AddStatic(shape, Pose.At(new(curved ? 0 : -0.5f, 0, 0)));
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape, Pose.At(new(curved ? 0 : -0.5f, 0, 0)));
        var q = new SupportEquivalenceQueryAnchor("band edge", Pose.At(new(float.ScaleB(1, curved ? -26 : -30), 0.6328125f, 0)),
            0.125f, 0, 0.0078125f, default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[curved ? 1 : 2];
        var joins = new ulong[elements.Length];
        var addresses = new int[elements.Length];
        var result = ((IAuthoredSupportQueries)world).QuerySupportNeighborhood(read, new(q.Radius, 0),
            q.Pose, q.Band, elements, joins, QueryFilter.StaticsOnly, addresses);
        Assert.Equal(elements.Length, result.Elements);
        Assert.All(elements, element => Assert.InRange(q.Band, element.SeparationLower, element.SeparationUpper));
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);
        var shortResult = ((IPhysicsSupportNeighborhood)world).QuerySupportNeighborhood(read, new(q.Radius, 0), q.Pose, q.Band, [], []);
        Assert.Equal(result.Elements, shortResult.RequiredElements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, shortResult, [], [], []).NumericFailure);

        var untouched = new SupportElement[elements.Length];
        var unjoined = new ulong[joins.Length];
        SupportDecisionOracle.MarkUnwritten(untouched, unjoined);
        var omitted = SupportNeighborhoodResult.Completed(world, read, 0);
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, omitted, untouched, unjoined, Enumerable.Repeat(-1, untouched.Length).ToArray()).NumericFailure);
        if (curved) return;
        var undercount = SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.CapacityExceeded, result.Elements - 1);
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, undercount, [], [], []).NumericFailure);
    }

    [Fact]
    public void NeighborhoodMembersFollowStaticThenElementOrder()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var shape = new BoxShape(new(0.5f));
        var owner = world.AddStatic(shape, Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape, Pose.Identity);
        var q = new SupportEquivalenceQueryAnchor("order", Pose.At(new(0.5f, 0.625f, 0)), 0.125f, 0, 0.0078125f,
            default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[2];
        var joins = new ulong[2];
        var addresses = new int[elements.Length];
        var result = ((IAuthoredSupportQueries)world).QuerySupportNeighborhood(read, new(q.Radius, 0),
            q.Pose, q.Band, elements, joins, QueryFilter.StaticsOnly, addresses);
        Assert.Equal(2, result.Elements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);

        (elements[0], elements[1]) = (elements[1], elements[0]);
        (addresses[0], addresses[1]) = (addresses[1], addresses[0]);
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlotLabelsCannotRelocateAnAuthoredAddress(bool curved)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        PhysicsShape shape = curved
            ? new CompoundShape([new(new SphereShape(0.5f), Pose.At(new(-1, 0, 0))), new(new SphereShape(0.5f), Pose.At(new(1, 0, 0)))])
            : new TriangleMeshShape([new(0, 0, 0), new(1, 0, 0), new(0, 0, 1), new(2, 0, 0), new(3, 0, 0), new(2, 0, 1)],
                [0, 1, 2, 3, 4, 5]);
        var owner = world.AddStatic(shape, Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape, Pose.Identity);
        var q = new SupportEquivalenceQueryAnchor("relabel", Pose.At(curved ? new(-1, 0.625f, 0) : new(0.25f, 0.125f, 0.25f)),
            0.125f, 0, 0.0001f, default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[1];
        var joins = new ulong[1];
        var addresses = new int[elements.Length];
        var result = ((IAuthoredSupportQueries)world).QuerySupportNeighborhood(read, new(q.Radius, 0),
            q.Pose, q.Band, elements, joins, QueryFilter.StaticsOnly, addresses);
        Assert.Equal(1, result.Elements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);

        var farElements = new SupportElement[1];
        var farAddresses = new int[1];
        Pose farPose = Pose.At(curved ? new(1, 0.625f, 0) : new(2.25f, 0.125f, 0.25f));
        var farResult = ((IAuthoredSupportQueries)world).QuerySupportNeighborhood(read, new(q.Radius, 0),
            farPose, q.Band, farElements, new ulong[1], QueryFilter.StaticsOnly, farAddresses);
        Assert.Equal(1, farResult.Elements);
        Assert.NotEqual(addresses[0], farAddresses[0]);
        int near = elements[0].ElementId, far = farElements[0].ElementId;
        var relabelled = RepresentedSupportScene.FromGeometry(shape, Pose.Identity,
            scene.Faces.Select(face => face with { ElementId = face.ElementId == near ? far : near }).ToArray(),
            scene.Tangents.Select(part => part with { ElementId = part.ElementId == near ? far : near }).ToArray());
        elements[0] = elements[0] with { ElementId = far };
        addresses[0] = farAddresses[0];
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, relabelled, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);
    }

    [NativePhysicsFact, Trait("Category", "PhysicsParity")]
    public void ExportedCornerIdsCannotRelocateAnAuthoredAddress()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.Create(true, Vector3.Zero);
        var cube = new ConvexHullShape(Enumerable.Range(0, 8).Select(i => new Vector3(
            (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)).ToArray());
        var owner = world.AddStatic(cube, Pose.Identity);
        using var read = world.AcquireQueryReadLease();
        var exported = JoltFootprintOracle.CaptureUnderRead(world, owner).Select(face => face.Face).ToArray();
        var q = new SupportEquivalenceQueryAnchor("cube", Pose.At(new(0, 1.125f, 0)), 0.125f, 0, 0.0001f,
            default, 0.8f, 0.5f, owner.Value, "");
        var incident = new CapsuleIncidentFace[1];
        var capability = (IAuthoredSupportQueries)world;
        var addresses = new int[incident.Length];
        var above = capability.QueryCapsuleFeature(read, owner, new(q.Radius, 0), q.Pose, q.Band, incident,
            QueryFilter.StaticsOnly, out int aboveFeature, addresses);
        var beneath = capability.QueryCapsuleFeature(read, owner, new(q.Radius, 0), Pose.At(new(0, -1.125f, 0)), q.Band,
            new CapsuleIncidentFace[1], QueryFilter.StaticsOnly, out int beneathFeature, new int[1]);
        Assert.Equal(CapsuleFeatureStatus.Complete, above.Status);
        Assert.Equal(CapsuleFeatureStatus.Complete, beneath.Status);
        Assert.NotEqual(aboveFeature, beneathFeature);
        var genuine = RepresentedSupportScene.FromJoltHull(cube, Pose.Identity, exported);
        Assert.Null(SupportDecisionOracle.AuditFeature(q, genuine, world, read, owner, false, above, incident, aboveFeature, addresses).NumericFailure);

        var mirrored = RepresentedSupportScene.FromJoltHull(cube, Pose.Identity, exported.Select(face =>
            face with { CornerSlots = face.CornerSlots!.Select(id => id ^ 2).ToArray() }).ToArray());
        addresses[0] = beneathFeature;
        Assert.NotNull(SupportDecisionOracle.AuditFeature(q, mirrored, world, read, owner, false,
            above, incident, beneathFeature, addresses).NumericFailure);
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
    [InlineData(true, "wide")]
    [InlineData(false, "wide")]
    [InlineData(true, "looseWitness")]
    [InlineData(false, "looseWitness")]
    [InlineData(true, "looseNormal")]
    [InlineData(false, "looseNormal")]
    public void RejectsInvalidNeighborhoodMember(bool curved, string fault)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        PhysicsShape shape = curved ? new SphereShape(0.5f) : new BoxShape(new(0.5f));
        var owner = world.AddStatic(shape, Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, shape, Pose.Identity);
        var q = new SupportEquivalenceQueryAnchor("member", Pose.At(new(0, 0.625f, 0)), 0.125f,
            0, 0.0001f, default, 0.8f, 0.5f, null, "");
        var elements = new SupportElement[1];
        var joins = new ulong[1];
        var addresses = new int[elements.Length];
        var result = ((IAuthoredSupportQueries)world).QuerySupportNeighborhood(read, new(q.Radius, 0),
            q.Pose, q.Band, elements, joins, QueryFilter.StaticsOnly, addresses);
        Assert.Equal(1, result.Elements);
        Assert.Null(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);
        switch (fault)
        {
            case "authored": addresses[0] = 99; break;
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
            case "wide":
                q = q with { Pose = Pose.At(new(0, 1.625f, 0)) };
                elements[0] = elements[0] with { SeparationLower = -1, SeparationUpper = 2 };
                break;
            case "looseWitness":
                elements[0] = elements[0] with { Witness = elements[0].Witness + new Vector3(0.0625f, 0, 0), PositionErrorMetres = 0.125f };
                break;
            case "looseNormal": elements[0] = elements[0] with { NormalError = 0.125f }; break;
        }
        Assert.NotNull(SupportDecisionOracle.AuditNeighborhood(q, scene, (IPhysicsSupportNeighborhood)world, read, result, elements, joins, addresses).NumericFailure);
    }

    [Theory]
    [InlineData("authoredFeature", false)]
    [InlineData("authoredFace", false)]
    [InlineData("slot", false)]
    [InlineData("slot", true)]
    [InlineData("kind", false)]
    [InlineData("kind", true)]
    [InlineData("capacity", false)]
    [InlineData("loosePosition", false)]
    [InlineData("looseSeparation", false)]
    [InlineData("looseNormal", false)]
    public void ClosestFeatureMustIdentifyTheRepresentedMinimum(string fault, bool vertex)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var box = new BoxShape(Vector3.One);
        var owner = world.AddStatic(box, Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var scene = RepresentedSupportScene.Capture(world, read, owner, box, Pose.Identity);
        var point = vertex ? new Vector3(1.0625f, 1.125f, 1.125f) : new Vector3(1.09375f, 1.125f, 0);
        var q = new SupportEquivalenceQueryAnchor("feature", Pose.At(point), vertex ? 0.1875f : 0.15625f,
            0, 0.0001f, default, 0.8f, 0.5f, owner.Value, "");
        var incident = new CapsuleIncidentFace[256];
        var capability = (IAuthoredSupportQueries)world;
        var addresses = new int[incident.Length];
        var original = capability.QueryCapsuleFeature(read, owner, new(q.Radius, 0), q.Pose, q.Band, incident,
            QueryFilter.StaticsOnly, out int authoredFeature, addresses);
        Assert.Equal(CapsuleFeatureStatus.Complete, original.Status);
        incident = incident.Take(original.Written).ToArray();
        addresses = addresses.Take(original.Written).ToArray();
        Assert.Null(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, original, incident, authoredFeature, addresses).NumericFailure);
        var kind = fault == "kind" ? (vertex ? CapsuleFeatureKind.ConvexCrease : CapsuleFeatureKind.Vertex) : original.Kind;
        incident = incident.Select(row => row with { Incidence = kind }).ToArray();
        var invalid = CapsuleFeatureResult.Completed(world, read, owner, 0, original.FeatureId + (fault == "slot" ? 1 : 0),
            kind, original.AxisPoint, original.GeometryPoint, original.SeparationNormal,
            original.SeparationLower - (fault == "looseSeparation" ? 0.125 : 0), original.SeparationUpper,
            fault == "loosePosition" ? 0.125f : original.PositionErrorMetres,
            fault == "looseNormal" ? 0.125f : original.NormalError, incident);
        if (fault == "authoredFeature") { invalid = original; authoredFeature = 99; }
        if (fault == "authoredFace") addresses[0] = 99;
        if (fault == "capacity")
        {
            var shortBuffer = Array.Empty<CapsuleIncidentFace>();
            var shortResult = capability.QueryCapsuleFeature(read, owner, new(q.Radius, 0), q.Pose, q.Band, shortBuffer,
                QueryFilter.StaticsOnly, out int shortFeature, []);
            Assert.Equal(original.Written, shortResult.RequiredCapacity);
            Assert.Null(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, shortResult, shortBuffer, shortFeature, []).NumericFailure);
            invalid = CapsuleFeatureResult.Refused(CapsuleFeatureStatus.CapacityExceeded, 42);
            incident = Enumerable.Repeat(SupportDecisionOracle.UntouchedFace, 256).ToArray();
            addresses = Enumerable.Repeat(-1, incident.Length).ToArray();
            authoredFeature = -1;
        }
        Assert.NotNull(SupportDecisionOracle.AuditFeature(q, scene, world, read, owner, false, invalid, incident, authoredFeature, addresses).NumericFailure);
    }
}
