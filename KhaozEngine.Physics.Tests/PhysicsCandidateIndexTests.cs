using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class PhysicsCandidateIndexTests
{
    const long Generation = 7;
    const int Sentinel = -2;

    [Theory]
    [InlineData(0f, false, false, false)]
    [InlineData(0f, true, false, false)]
    [InlineData(100_000f, true, false, false)]
    [InlineData(0f, true, true, false)]
    [InlineData(0f, false, false, true)]
    [InlineData(0f, true, false, true)]
    [InlineData(100_000f, true, false, true)]
    [InlineData(0f, true, true, true)]
    [Trait("Issue", "2052")]
    public void OutwardIndexMatchesExhaustiveLeafOracle(float origin, bool rotated, bool compound, bool prepared)
    {
        var orientation = rotated ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f) : Quaternion.Identity;
        InstalledColliderLeaf[] installed =
        [
            Box(1, 0, origin, orientation),
            Box(compound ? 1 : 2, compound ? 1 : 0, origin + 7, orientation),
            Box(3, 0, origin + 16, Quaternion.Identity)
        ];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        var index = snapshot!.Index;
        if (prepared) index.Prepare();

        var selection = new PhysicsSelection(Generation);
        int[] candidates = new int[installed.Length];
        bool? indexed = null;
        var previousAudit = PhysicsCandidateIndex.ExchangeAudit((_, usedIndex, _, _) => indexed = usedIndex);
        try
        {
            foreach (var leaf in installed)
            {
                var bounds = CornerBounds(leaf);
                var query = new PhysicsAabb(bounds.Upper, bounds.Upper);
                int[] expected = Enumerable.Range(0, installed.Length)
                    .Where(i => OracleIntersects(query, CornerBounds(installed[i]))).ToArray();
                Assert.NotEmpty(expected);
                indexed = null;
                Assert.Equal(PhysicsEvidenceStatus.Complete, index.Collect(query, selection, candidates, out int count));
                Assert.Equal<bool?>(prepared, indexed);
                Assert.Equal(count, candidates[..count].Distinct().Count());
                Assert.All(expected, candidate => Assert.Contains(candidate, candidates[..count]));
                int[] separated = Enumerable.Range(0, installed.Length)
                    .Where(i => !OracleIntersects(query, installed[i].Bounds)).ToArray();
                Assert.NotEmpty(separated);
                Assert.All(separated, candidate => Assert.DoesNotContain(candidate, candidates[..count]));
            }
        }
        finally { PhysicsCandidateIndex.ExchangeAudit(previousAudit); }
    }

    [Theory]
    [InlineData("missing child")]
    [InlineData("inward bound")]
    [InlineData("stale revision")]
    [InlineData("work limit")]
    [InlineData("unproved leaf")]
    public void SelectedUnprovedLeafOrIncompleteManifestCannotProduceAPrefix(string defect)
    {
        var nearby = Box(1, 0, 0, Quaternion.Identity);
        var distant = Box(2, 0, 100, Quaternion.Identity);
        InstalledColliderLeaf[] installed = [nearby, distant];
        ColliderLeafKey[] manifest = defect == "missing child"
            ? [Key(nearby), Key(distant), new(2, 1, distant.ShapeRevision)]
            : Manifest(installed);
        if (defect == "inward bound") installed[1] = distant with { Upper = distant.Pose.Position };
        if (defect == "stale revision") installed[1] = distant with { ShapeRevision = distant.ShapeRevision + 1 };
        if (defect == "unproved leaf") installed[1] = distant with { Certified = false };

        var selection = new PhysicsSelection(Generation, MaximumWork: defect == "work limit" ? 1 : 4096);
        var query = new PhysicsAabb(new(-1), new(1));
        int[] candidates = [Sentinel, Sentinel];
        bool created = PhysicsEvidenceSnapshot.TryCreate(Generation, installed, manifest, out var snapshot);
        if (defect is "missing child" or "inward bound" or "stale revision")
        {
            Assert.False(created);
            Assert.Null(snapshot);
        }
        else
        {
            Assert.True(created);
        }

        Assert.Equal(PhysicsEvidenceStatus.Unresolved,
            PhysicsCandidateIndex.Collect(snapshot, query, selection, candidates, out int required));
        Assert.Equal(0, required);
        Assert.Equal([Sentinel, Sentinel], candidates);
    }

    [Fact]
    public void ExclusionRemovesAnUncertifiedCurvedSourceBeforeCertification()
    {
        var center = new Vector3(100, 0, 0);
        var x = FeaturePoint.Exact(Vector3.UnitX);
        var y = FeaturePoint.Exact(Vector3.UnitY);
        var z = FeaturePoint.Exact(Vector3.UnitZ);
        var representedY = FeaturePoint.Exact(new Vector3(0, 0.99f, 0));
        var map = InstalledPoseOperator.CreateForTests(x, y, z, center, x, representedY, z);
        InstalledColliderLeaf sphere = new(2, 0, 3, Pose.At(center), new SphereShape(0.5f), default,
            center - new Vector3(2), center + new Vector3(2), 0, false) { ExactMap = map };
        InstalledColliderLeaf[] installed = [Box(1, 0, 0, Quaternion.Identity), sphere];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));

        var query = new PhysicsAabb(new(-1), new(1));
        int[] candidates = [Sentinel, Sentinel];
        Assert.Equal(PhysicsEvidenceStatus.Unresolved, snapshot.Index.Collect(query, new PhysicsSelection(Generation),
            candidates, out int required));
        Assert.Equal(0, required);
        Assert.Equal([Sentinel, Sentinel], candidates);

        var selection = new PhysicsSelection(Generation, ExcludedStaticBodyIds: new[] { 2 });
        Assert.Equal(PhysicsEvidenceStatus.Complete, snapshot.Index.Collect(query, selection, candidates, out required));
        Assert.Equal(1, required);
        Assert.Equal([0, Sentinel], candidates);
    }

    [Fact]
    public void SnapshotSweepEnclosesClosedFirstEvent()
    {
        InstalledColliderLeaf[] installed = [Box(1, 0, 0, Quaternion.Identity)];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        int[] candidates = new int[1];
        var selection = new PhysicsSelection(Generation);
        var result = PhysicsProofQueries.SweepCapsuleCertified(new(snapshot, selection),
            new CapsuleQueryDimensions(0.25f, 0), Pose.At(new(0, 3, 0.25f)), new(0, -2, 0),
            candidates, new CapsuleSweepProofScratch());
        Assert.Equal(CapsuleSweepStatus.Hit, result.Status);
        Assert.InRange(1.25f, result.ClearThroughDistance, result.ImpactDistance!.Value);
        Assert.InRange(result.CertifiedErrorMetres, 0, 0.001f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ContactPayloadIsDeduplicatedAndRequiresTheWholeDestination(int capacity)
    {
        var proof = new CapsuleContactProof();
        Assert.True(proof.Add(1, false, 0, new(Vector3.UnitY, 0.125f, 4), 0.01f));
        Assert.True(proof.Add(1, false, 0, new(Vector3.UnitX, -0.005f, 7), 0.01f));
        Assert.True(proof.Add(1, false, 0, new(Vector3.UnitY, 0.125f, 3), 0.01f));
        var sentinel = new CapsuleContact(Vector3.Zero, 42, false, -1, -1, -1);
        var destination = new CapsuleContact[capacity];
        Array.Fill(destination, sentinel);
        var result = proof.Publish(destination, 0.0001f);
        Assert.Equal(2, result.RequiredCapacity);
        if (capacity == 1)
        {
            Assert.False(result.Complete);
            Assert.Equal(0, result.Written);
            Assert.Equal(sentinel, destination[0]);
            return;
        }
        Assert.True(result.Complete);
        Assert.Equal(destination.Length, result.Written);
        Assert.Contains(new CapsuleContact(Vector3.UnitY, -0.125f, false, 1, 0, 3), destination);
        Assert.Contains(new CapsuleContact(Vector3.UnitX, 0.005f, false, 1, 0, 7), destination);
    }

    [Fact]
    public void IndexReportsRequiredCapacityWithoutWritingAPrefix()
    {
        InstalledColliderLeaf[] installed = [Box(1, 0, 0, Quaternion.Identity), Box(2, 0, 1, Quaternion.Identity)];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        int[] candidates = [Sentinel];
        var status = snapshot!.Index.Collect(new PhysicsAabb(new(-1), new(1)), new PhysicsSelection(Generation),
            candidates, out int required);
        Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, status);
        Assert.Equal(2, required);
        Assert.Equal([Sentinel], candidates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetrievedGeometryCannotInvalidateAdmittedBounds(bool hull)
    {
        Vector3[] vertices = hull ? CapsuleFeatureTopology.BoxVertices(Vector3.One) : TriangleVertices();
        int[] indices = [0, 1, 2];
        int[][]? faces = hull ? CapsuleFeatureTopology.BoxFaces.Select(face => face.ToArray()).ToArray() : null;
        PhysicsShape shape = hull ? new ConvexHullShape(vertices) : new TriangleMeshShape(vertices, indices);
        InstalledColliderLeaf leaf = new(1, 0, 3, Pose.Identity, shape, default, new(-2), new(2), 0, true)
        {
            HullFaces = faces
        };
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, [leaf], [Key(leaf)], out var snapshot));
        var selection = new PhysicsSelection(Generation);
        var scratch = new CapsuleSweepProofScratch();
        CapsuleSweepResult StationaryAt(float x) => PhysicsProofQueries.SweepCapsuleCertified(new(snapshot, selection),
            new CapsuleQueryDimensions(0.25f, 0), Pose.At(new(x, 0.125f, 0)), Vector3.Zero, new int[1], scratch);
        var before = StationaryAt(0);
        Assert.Equal(CapsuleSweepStatus.Hit, before.Status);

        MoveVertices(vertices);
        indices[0] = 2;
        if (faces is not null) faces[0][0] = 7;

        if (snapshot!.Leaves[0].Represented is TriangleMeshShape retrievedMesh)
            MoveVertices(retrievedMesh.Vertices);
        if (snapshot.Leaves[0].Represented is ConvexHullShape retrievedHull)
            MoveVertices(retrievedHull.Points);

        Assert.Equal(before, StationaryAt(0));
        Assert.Equal(CapsuleSweepStatus.Clear, StationaryAt(100).Status);

        static void MoveVertices(Span<Vector3> vertices)
        {
            for (int i = 0; i < vertices.Length; i++) vertices[i].X += 100;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManifestRefusesMixedMeshAndConvexLeavesUnderOneStatic(bool meshFirst)
    {
        var mesh = new InstalledColliderLeaf(1, 0, 3, Pose.Identity,
            new TriangleMeshShape(TriangleVertices(), [0, 1, 2]), new[] { 259 }, new(-2), new(2), 0, true);
        var convex = Box(1, 1, 0, Quaternion.Identity);
        InstalledColliderLeaf[] installed = meshFirst ? [mesh, convex] : [convex, mesh];
        Assert.False(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        Assert.Null(snapshot);
        int[] candidates = [Sentinel, Sentinel];
        Assert.Equal(PhysicsEvidenceStatus.Unresolved, PhysicsCandidateIndex.Collect(snapshot, PhysicsAabb.AllFinite,
            new PhysicsSelection(Generation), candidates, out int required));
        Assert.Equal(0, required);
        Assert.Equal([Sentinel, Sentinel], candidates);
    }

    [Theory]
    [InlineData(0, CapsuleSweepStatus.Hit)]
    [InlineData(1, CapsuleSweepStatus.Hit)]
    [InlineData(2, CapsuleSweepStatus.Unresolved)]
    public void CylinderCompletesWithExactOrProvedOperationalGeometry(int sourceModel, CapsuleSweepStatus expected)
    {
        InstalledColliderLeaf leaf = new(1, 0, 3, Pose.Identity, new CylinderShape(0.75f, 2f), default,
            new(-2), new(2), 0, true)
        {
            SweepError = sourceModel == 0 ? null : OperationalError
        };
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, [leaf], [Key(leaf)], out var snapshot));
        var selection = new PhysicsSelection(Generation);
        var result = PhysicsProofQueries.SweepCapsuleCertified(new(snapshot, selection),
            new CapsuleQueryDimensions(0.25f, 0), Pose.Identity, Vector3.Zero, new int[1], new CapsuleSweepProofScratch());
        Assert.Equal(expected, result.Status);
        if (result.IsComplete) Assert.Equal(0f, result.ImpactDistance);

        bool OperationalError(in InstalledSweepLeaf source, Vector3 centre, Vector3 delta, float half, out double error)
        {
            error = 0;
            return sourceModel == 1;
        }
    }

    [Theory]
    [InlineData("different axis", CapsuleSweepStatus.Unresolved)]
    [InlineData("different radial basis", CapsuleSweepStatus.Unresolved)]
    [InlineData("matching", CapsuleSweepStatus.Hit)]
    public void CallbackFreeCylinderRequiresAgreementBetweenBothMaps(string source, CapsuleSweepStatus expected)
    {
        var x = FeaturePoint.Exact(Vector3.UnitX);
        var y = FeaturePoint.Exact(Vector3.UnitY);
        var z = FeaturePoint.Exact(Vector3.UnitZ);
        var upside = FeaturePoint.Exact(-Vector3.UnitY);
        var backward = FeaturePoint.Exact(-Vector3.UnitX);
        var map = source switch
        {
            "different axis" => InstalledPoseOperator.CreateForTests(x, y, z, Vector3.Zero, x, z, upside),
            "different radial basis" => InstalledPoseOperator.CreateForTests(x, y, z, Vector3.Zero, z, y, backward),
            _ => InstalledPoseOperator.CreateForTests(x, z, upside, Vector3.Zero, x, z, upside)
        };
        InstalledColliderLeaf leaf = new(1, 0, 3, Pose.Identity, new CylinderShape(0.75f, 2f), default,
            new(-2), new(2), 0, true) { ExactMap = map };
        bool admitted = PhysicsEvidenceSnapshot.TryCreate(Generation, [leaf], [Key(leaf)], out var snapshot);
        var selection = new PhysicsSelection(Generation);
        var result = PhysicsProofQueries.SweepCapsuleCertified(new(snapshot, selection),
            new CapsuleQueryDimensions(0.25f, 0), Pose.At(new(0, 0, 1.125f)), Vector3.Zero, new int[1],
            new CapsuleSweepProofScratch());
        Assert.Equal(expected, result.Status);
        Assert.Equal(source == "matching", admitted);
    }

    [Theory]
    [InlineData("enclosed", 0f, false)]
    [InlineData("non-binary32", 0f, false)]
    [InlineData("mismatched", 0f, false)]
    [InlineData("mismatched", 100f, false)]
    [InlineData("matching", 100f, true)]
    [Trait("Issue", "2053")]
    public void CurvedSourceAdmissionPrecedesBothSupportQueries(string source, float centerX, bool expectedAdmitted)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        long generation = lease.GeometryGeneration;
        var selection = new PhysicsSelection(generation, SourceWorld: world);
        var y = new FeaturePoint(FeatureNumber.Exact(0), source switch
        {
            "enclosed" => FeatureNumber.Enclosed(GeometryInterval.Enclose(0.99, 1.01)),
            "non-binary32" => FeatureNumber.Exact(1 + Math.ScaleB(1, -40)),
            _ => FeatureNumber.Exact(1)
        }, FeatureNumber.Exact(0));
        var representedY = source == "mismatched" ? FeaturePoint.Exact(new Vector3(0, 0.99f, 0)) : y;
        var x = FeaturePoint.Exact(Vector3.UnitX);
        var z = FeaturePoint.Exact(Vector3.UnitZ);
        var center = new Vector3(centerX, 0, 0);
        var map = InstalledPoseOperator.CreateForTests(x, y, z, center, x, representedY, z);
        Assert.True(map.IsResolved);
        InstalledColliderLeaf leaf = new(1, 0, 3, Pose.At(center), new SphereShape(0.5f), default,
            center - new Vector3(2), center + new Vector3(2), 0, true) { ExactMap = map };
        bool admitted = PhysicsEvidenceSnapshot.TryCreate(generation, [leaf], [Key(leaf)], out var snapshot, world);
        var input = new PhysicsProofInput(snapshot, selection);
        var expectedStatus = expectedAdmitted ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unresolved;

        var probe = new CapsuleShape(0.25f, 0);
        var pose = Pose.At(new(0, 0.75f, 0));
        int[] candidates = [Sentinel];
        var elementSentinel = new SupportElement { ElementId = 42 };
        SupportElement[] elements = [elementSentinel];
        ulong[] joins = [ulong.MaxValue];
        var neighborhood = PhysicsProofQueries.QuerySupportNeighborhood(input, probe, pose,
            0.001f, elements, joins, candidates, new SupportNeighborhoodProof(), new CapsuleFeatureCaptureScratch());
        Assert.Equal(expectedStatus, neighborhood.Status);
        Assert.Equal([elementSentinel], elements);
        Assert.Equal([ulong.MaxValue], joins);

        var proposal = new SupportFootprintProposal(probe, pose, 1);
        var request = new SupportFootprintRequest(Vector2.Zero, probe.Radius, 0.49, 0.51, 0.8f, 0.0001f, proposal, proposal);
        var memberSentinel = new SupportFootprintMember { ElementId = 42 };
        SupportFootprintMember[] members = [memberSentinel];
        var proof = new SupportFootprintProof();
        var footprintStatus = PhysicsProofQueries.CollectSupportFootprint(input, request,
            members, joins, candidates, proof, new CapsuleFeatureCaptureScratch());
        Assert.Equal(expectedStatus, footprintStatus);
        if (expectedAdmitted)
        {
            var result = proof.Commit(world, lease, members, joins, certificationJoins: false);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Same(lease, result.Lease);
            Assert.Same(world, result.SourceWorld);
            Assert.Equal(generation, result.GeometryGeneration);
            Assert.Equal(0, result.Members);
            Assert.Equal(0, result.Witnesses);
            Assert.Equal(0, result.RequiredElements);
            Assert.Equal(0, result.JoinWordsPerRow);
            Assert.Equal(SupportProposalStatus.Miss, result.AxisVerdict.Status);
            Assert.Equal(SupportProposalStatus.Miss, result.FootVerdict.Status);
        }
        Assert.Equal([memberSentinel], members);
        Assert.Equal([ulong.MaxValue], joins);
        Assert.Equal([Sentinel], candidates);
        Assert.Equal(expectedAdmitted, admitted);
    }

    [Theory]
    [InlineData(8192, true)]
    [InlineData(8193, false)]
    public void ContactSampleWorkLimitCountsEvenSamplesAboveTheMargin(int perLeaf, bool withinBudget)
    {
        var samples = Enumerable.Repeat(new PhysicsContactSample(Vector3.UnitY, -1, 0), perLeaf).ToList();
        var proof = new CapsuleContactSampleAccumulator(0.01f, 2);
        Assert.True(proof.TryAddLeaf(1, false, 0, samples, 0));
        proof.TryAddLeaf(2, false, 0, samples, 0);

        var sentinel = new CapsuleContact { FeatureId = 42 };
        CapsuleContact[] destination = [sentinel];
        var result = proof.Publish(destination, 0.0001f);
        Assert.Equal(withinBudget, result.Complete);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.RequiredCapacity);
        Assert.Equal(sentinel, destination[0]);
    }

    static Vector3[] TriangleVertices() => [new(-1, 0, -1), new(1, 0, -1), new(0, 0, 1)];

    static ColliderLeafKey[] Manifest(InstalledColliderLeaf[] installed) => installed.Select(Key).ToArray();

    static ColliderLeafKey Key(InstalledColliderLeaf leaf) => new(leaf.LogicalBodyId, leaf.LeafId, leaf.ShapeRevision);

    static InstalledColliderLeaf Box(int body, int child, float x, Quaternion rotation)
    {
        var center = new Vector3(x, -0.5f, 0.25f);
        return new(body, child, 3, new(center, rotation), new BoxShape(new(1, 2, 0.5f)), default,
            center - new Vector3(3), center + new Vector3(3), 0, true);
    }

    static PhysicsAabb CornerBounds(InstalledColliderLeaf leaf)
    {
        Vector3 half = Assert.IsType<BoxShape>(leaf.Represented).HalfExtents;
        Vector3 lower = new(float.PositiveInfinity), upper = new(float.NegativeInfinity);
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
        {
            Vector3 point = Vector3.Transform(new Vector3(x * half.X, y * half.Y, z * half.Z), leaf.Pose.Orientation)
                + leaf.Pose.Position;
            lower = Vector3.Min(lower, point);
            upper = Vector3.Max(upper, point);
        }
        return new(lower, upper);
    }

    static bool OracleIntersects(PhysicsAabb a, PhysicsAabb b) =>
        !(a.Upper.X < b.Lower.X || a.Lower.X > b.Upper.X || a.Upper.Y < b.Lower.Y ||
          a.Lower.Y > b.Upper.Y || a.Upper.Z < b.Lower.Z || a.Lower.Z > b.Upper.Z);
}
