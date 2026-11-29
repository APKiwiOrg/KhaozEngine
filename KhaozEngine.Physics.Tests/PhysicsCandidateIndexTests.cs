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
    [InlineData(0f, false, false)]
    [InlineData(0f, true, false)]
    [InlineData(100_000f, true, false)]
    [InlineData(0f, true, true)]
    public void OutwardIndexMatchesExhaustiveLeafOracle(float origin, bool rotated, bool compound)
    {
        var orientation = rotated ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f) : Quaternion.Identity;
        InstalledColliderLeaf[] installed =
        [
            Box(1, 0, origin, orientation),
            Box(compound ? 1 : 2, compound ? 1 : 0, origin + 7, orientation),
            Box(3, 0, origin + 16, Quaternion.Identity)
        ];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        var selection = new PhysicsSelection(Generation);
        int[] candidates = new int[installed.Length];
        foreach (var leaf in installed)
        {
            var bounds = CornerBounds(leaf);
            var query = new PhysicsAabb(bounds.Upper, bounds.Upper);
            int[] expected = Enumerable.Range(0, installed.Length)
                .Where(i => OracleIntersects(query, CornerBounds(installed[i]))).ToArray();
            Assert.NotEmpty(expected);
            Assert.Equal(PhysicsEvidenceStatus.Complete, snapshot!.Index.Collect(query, selection, candidates, out int count));
            Assert.Equal(count, candidates[..count].Distinct().Count());
            Assert.All(expected, candidate => Assert.Contains(candidate, candidates[..count]));
        }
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
    public void ExclusionRemovesUnprovedBodyBeforeCertification()
    {
        InstalledColliderLeaf[] installed =
        [
            Box(1, 0, 0, Quaternion.Identity),
            Box(2, 0, 100, Quaternion.Identity) with { Certified = false }
        ];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        var query = new PhysicsAabb(new(-1), new(1));
        var selection = new PhysicsSelection(Generation, ExcludedStaticBodyIds: new[] { 2 });
        int[] candidates = [Sentinel, Sentinel];
        Assert.Equal(PhysicsEvidenceStatus.Complete, snapshot!.Index.Collect(query, selection, candidates, out int required));
        Assert.Equal(1, required);
        Assert.Equal([0, Sentinel], candidates);
    }

    [Fact]
    public void SnapshotSweepEnclosesClosedFirstEvent()
    {
        InstalledColliderLeaf[] installed = [Box(1, 0, 0, Quaternion.Identity)];
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, Manifest(installed), out var snapshot));
        int[] candidates = new int[1];
        var result = PhysicsProofQueries.SweepCapsuleCertified(snapshot, new PhysicsSelection(Generation),
            new CapsuleQueryDimensions(0.25f, 0), Pose.At(new(0, 3, 0.25f)), new(0, -2, 0),
            candidates, new CapsuleSweepProofScratch());
        Assert.Equal(CapsuleSweepStatus.Hit, result.Status);
        Assert.InRange(1.25f, result.ClearThroughDistance, result.ImpactDistance!.Value);
        Assert.InRange(result.CertifiedErrorMetres, 0, 0.001f);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public void ContactPublicationRequiresCurrentSamplesAndWholeDestination(bool stale, int capacity)
    {
        var leaf = Box(1, 0, 0, Quaternion.Identity);
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, [leaf], [Key(leaf)], out var snapshot));
        var samples = new PhysicsContactSample[]
        {
            new(Vector3.UnitY, 0.125f, 4),
            new(Vector3.UnitX, -0.005f, 7),
            new(Vector3.UnitY, 0.125f, 3)
        };
        PhysicsLeafContacts[] source = [new(stale ? Generation - 1 : Generation, Key(leaf), samples)];
        var sentinel = new CapsuleContact(Vector3.Zero, 42, false, -1, -1, -1);
        var destination = new CapsuleContact[capacity];
        Array.Fill(destination, sentinel);
        var result = PhysicsProofQueries.QueryCapsuleContacts(snapshot, new PhysicsSelection(Generation),
            new CapsuleQueryDimensions(0.25f, 0), Pose.At(Vector3.Zero), 0.01f, source, 0.0001f,
            destination, new int[1], new CapsuleContactProof());
        if (stale || capacity == 1)
        {
            Assert.False(result.Complete);
            Assert.Equal(0, result.Written);
            Assert.Equal(stale ? 0 : 2, result.RequiredCapacity);
            Assert.All(destination, contact => Assert.Equal(sentinel, contact));
            return;
        }
        Assert.True(result.Complete);
        Assert.Equal(destination.Length, result.Written);
        Assert.Contains(new CapsuleContact(Vector3.UnitY, -0.125f, false, 1, 0, 3), destination);
        Assert.Contains(new CapsuleContact(Vector3.UnitX, 0.005f, false, 1, 0, 7), destination);
    }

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
