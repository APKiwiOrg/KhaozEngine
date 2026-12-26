using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Trait("Issue", "2320")]
public sealed class NativePlacementPayloadSharingTests
{
    [Fact]
    public void RepeatedPlacements_RetainOnlyOneMeshPerTierAndPart()
    {
        using var fixture = ResidencyFixture.Placement();
        var scope = ResidencyFixture.Window();
        var original = fixture.State(scope);
        AddPlacements(fixture, 2, 11, 0);
        var repeated = fixture.State(scope);
        using var input = MapPreparedInputLease.LoadSelected(original.Closure, ["prop-a"], [], original.Extents, new(new())).Input!;
        var first = Prepare(original, input);
        var next = Prepare(repeated, input);
        using var firstBatch = first.Batch;
        using var nextBatch = next.Batch;
        var single = Record(firstBatch);
        var many = Record(nextBatch);
        int extra = repeated.Source.Acquire(scope).Scene!.Placements.Count - 1;
        int tiersAndParts = single.Resources.Count;
        Assert.True(tiersAndParts > 0);
        Assert.Equal(tiersAndParts * (extra + 1), many.Resources.Count);
        var payloads = many.Resources.Select(resource => Assert.IsType<MapRigidResource>(resource.Payload)).ToArray();
        Assert.Equal(tiersAndParts, payloads.Select(payload => payload.BorrowMesh.Vertices).Distinct().Count());
        Assert.Equal(tiersAndParts, payloads.Select(payload => payload.BorrowMesh.Indices32).Distinct().Count());

        foreach (var tierPart in many.Resources.GroupBy(resource => (resource.Reference.Key.Lod, resource.Reference.Key.PartId)))
        {
            var expected = Assert.Single(single.Resources, resource => (resource.Reference.Key.Lod, resource.Reference.Key.PartId) == tierPart.Key);
            foreach (var resource in tierPart)
            {
                Assert.Equal(expected.PayloadDigest, resource.PayloadDigest);
                Assert.Same(tierPart.First().Payload, resource.Payload);
            }
        }
        Assert.Equal(single.Draws, many.Draws.Where(draw => draw.Resource.Key.OwnerId == "near"));
        Assert.Equal(extra + 1, many.Draws.Select(draw => draw.Resource.Key.OwnerId).Distinct().Count());

        long placementRows = 256L * extra;
        long partReferences = 256L * tiersAndParts * extra;
        long lookupRows = 64L * (LookupCapacity(many.Resources.Count) - LookupCapacity(tiersAndParts));
        long added = placementRows + partReferences + lookupRows;
        Assert.Equal(added, nextBatch.RetainedBytes - firstBatch.RetainedBytes);
        Assert.Equal(added, nextBatch.PreparationChargeBytes - firstBatch.PreparationChargeBytes);
        Assert.Equal(nextBatch.PreparationChargeBytes, next.Admission.RetainedBytes);
        Assert.Equal(0, next.Admission.WorkspaceBytes);

        var shared = payloads[0];
        var vertices = shared.Mesh.Vertices;
        var originalVertex = vertices[0];
        vertices[0] = default;
        firstBatch.Dispose();
        Assert.Equal(0, first.Admission.RetainedBytes);
        Assert.Equal(originalVertex, shared.Mesh.Vertices[0]);
        nextBatch.Dispose();
        Assert.Equal(0, next.Admission.RetainedBytes);
        Assert.Equal(originalVertex, shared.Mesh.Vertices[0]);
    }

    [Fact]
    public void DistinctDecodedAssets_KeepTheirOwnGeometryAndMaterialMaps()
    {
        using var fixture = ResidencyFixture.Placement(NativeRenderAssetFixtures.Create("foliage"));
        fixture.Document.Placements =
        [
            new MapPlacement { Id = "a", AssetId = "A", Kind = "cosmetic", NumericId = 1, Y = 0 },
            new MapPlacement { Id = "b", AssetId = "B", Kind = "cosmetic", NumericId = 2, X = 1, Y = 0 }
        ];
        var state = fixture.State(ResidencyFixture.Window());
        using var input = MapPreparedInputLease.LoadSelected(state.Closure, ["A", "B"], [], state.Extents, new(new())).Input!;
        using var batch = Prepare(state, input).Batch;
        var set = Record(batch);
        var first = Part("a");
        var second = Part("b");
        Assert.NotSame(first.BorrowMesh.Vertices, second.BorrowMesh.Vertices);
        Assert.Equal(0.5f, first.Maps.AlphaCutoff);
        Assert.Equal(0.25f, second.Maps.AlphaCutoff);
        Assert.NotEqual(first.Mesh.Vertices.Min(v => v.Position.Y), second.Mesh.Vertices.Min(v => v.Position.Y));

        MapRigidResource Part(string owner) => Assert.IsType<MapRigidResource>(Assert.Single(set.Resources,
            resource => resource.Reference.Key.OwnerId == owner && resource.Reference.Key.Lod == 0 &&
                resource.Reference.Key.PartId == "part/0").Payload);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetiringEitherArea_LeavesTheKeptBatchPayloadsChargedOnce(bool retireFirst)
    {
        using var fixture = ResidencyFixture.Placement();
        AddPlacements(fixture, 2, 2, 1);
        AddPlacements(fixture, 3, 4, 20);
        var a = ResidencyFixture.Window();
        var b = ResidencyFixture.Window(18, 24);
        var state = fixture.State(a, b);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 },
            new(MaxDisposalsPerUpdate: 64), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var keep = retireFirst ? b : a;
        var original = residency.AcceptedPlans.Single(plan => plan.Key.ScopeDigest == keep.Digest);
        var payloads = original.PayloadResources.Select(resource => resource.Payload).OfType<MapRigidResource>().ToArray();
        Assert.True(payloads.Length > payloads.Distinct(ReferenceEqualityComparer.Instance).Count());
        var handles = residency.AcceptedPlans.SelectMany(plan => plan.Resources).Where(resource => resource.Payload is MapRigidResource)
            .Select(resource =>
            {
                Assert.True(residency.TryGetHandle(resource.Reference, out var handle));
                return handle;
            }).ToArray();
        Assert.Equal(handles.Length, handles.Distinct().Count());
        Audit();
        residency.SetWindows([keep]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(payloads, Assert.Single(residency.AcceptedPlans).PayloadResources.Select(resource => resource.Payload).OfType<MapRigidResource>());
        Audit();
        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Empty(residency.AssetCache.InventoryForTests);
        Audit();

        void Audit() => Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
    }

    static void AddPlacements(ResidencyFixture fixture, int first, int last, float x)
    {
        for (int i = first; i <= last; i++)
            fixture.Document.Placements.Add(new MapPlacement { Id = $"prop-{i}", AssetId = "prop-a", Kind = "cosmetic",
                NumericId = i, X = x, Z = (i - first) * .25f, Y = 0 });
    }

    static (MapPlacementRenderBatch Batch, MapSceneAdmission Admission) Prepare(MapRenderSourceState state, MapPreparedInputLease input)
    {
        var scene = state.Source.Acquire(Assert.Single(state.Windows)).Scene!;
        var policy = state.Policy.Placements;
        var routing = MapPlacementRouting.Create(scene, policy, state.Policy.AnimatedAssets).Routing!;
        var admission = new MapSceneAdmission(state.Source.Data.Limits);
        using var active = admission.Enter();
        return (NativeMapPlacements.Prepare(scene, input, policy, routing), admission);
    }

    static MapDrawSet Record(MapPlacementRenderBatch batch)
    {
        var recorder = new MapDrawRecorder();
        batch.Register(NativeMapPlacementTests.Stamp, recorder);
        batch.Record(NativeMapPlacementTests.Frame, recorder);
        return recorder.Snapshot();
    }

    static int LookupCapacity(int count)
    {
        var entries = new Dictionary<int, int>();
        for (int i = 0; i < count; i++) entries.Add(i, i);
        return entries.EnsureCapacity(0);
    }
}
