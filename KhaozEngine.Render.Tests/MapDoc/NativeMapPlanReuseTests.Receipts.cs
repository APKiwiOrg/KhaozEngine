using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class NativeMapPlanReuseTests
{
    [Fact]
    public void ReorderedPlacementLayers_RebuildAndDrawInTheNewOrder()
    {
        using var fixture = ResidencyFixture.Placement(NativeRenderAssetFixtures.Create("foliage"));
        fixture.Document.Placements =
        [
            new MapPlacement { Id = "first", AssetId = "A", Kind = "cosmetic", NumericId = 1, X = 0, Y = 0 },
            new MapPlacement { Id = "second", AssetId = "B", Kind = "cosmetic", NumericId = 2, X = 1, Y = 0 }
        ];
        var state = fixture.State(ResidencyFixture.Window());
        var x = new MapPlacementLayer("x", new HashSet<string> { "A" }, [10], 0, 100, 0, 0, 0, true);
        var y = new MapPlacementLayer("y", new HashSet<string> { "B" }, [10], 0, 100, 0, 0, 0, true);
        state = state with { Policy = Policy([x, y]) };
        var reordered = state with { Policy = Policy([y, x]) };
        Assert.Equal(state.Policy.Digest, reordered.Policy.Digest);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), null, scheduler);
        using var rebuilt = new MapRenderResidency(reordered, new ResidencyDevice(), null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        ResidencyFixture.Complete(rebuilt, scheduler);
        var before = PlacementDraws(residency);
        residency.RequestReplacement(reordered);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(0, residency.LastBuildReceipt!.KeptAreas);
        Assert.Equal(new[] { "first", "second" }, before.Distinct());
        var after = PlacementDraws(residency);
        Assert.Equal(new[] { "second", "first" }, after.Distinct());
        Assert.Equal(PlacementDraws(rebuilt), after);

        MapRenderPolicy Policy(MapPlacementLayer[] layers) => new(new(layers, 100), state.Policy.AnimatedAssets,
            state.Policy.Foliage, state.Policy.Water, state.Policy.MaterialResourceIds, state.Policy.TerrainMaterials);
        static string[] PlacementDraws(MapRenderResidency residency) => ResidencyFixture.Draw(residency).Draws
            .Where(draw => draw.Resource.Key.Kind == MapRenderKind.Placement).Select(draw => draw.Resource.Key.OwnerId).ToArray();
    }

    [Fact]
    public void CountingReboundRows_DoesNotAllocateFoliageBindings()
    {
        using var fixture = ResidencyFixture.Foliage();
        var state = fixture.FoliageState();
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        residency.SetWindows(state.Windows);
        ResidencyFixture.Complete(residency, scheduler);
        var rebound = Assert.Single(residency.AcceptedPlans);
        Assert.Contains(rebound.PayloadResources, resource => resource.Payload is MapFoliageResource);
        long expected = MapRenderPlanBinding.Bytes(rebound);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long bytes = MapRenderPlanBinding.Bytes(rebound);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected, bytes);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededBuild_RefreshesItsReceiptOnlyWhileItIsLast(bool newerEnded)
    {
        using var fixture = ResidencyFixture.Placement();
        var (state, b, c) = PlacementWindows(fixture);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), new(MaxWorkers: 1), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var proposal = residency.SetWindows([b, c]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        residency.ObserveBuildChargeForTests = (_, _) =>
        {
            residency.Lifetime.ObserveCpuForTests = _ =>
            {
                if (entered.TrySetResult()) release.Task.GetAwaiter().GetResult();
            };
        };
        var worker = Task.Run(scheduler.RunAll);
        MapRenderBuildReceipt recorded;
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, worker));
            var next = newerEnded ? residency.SetWindows([b with { MotionPaddingMetres = -1 }]) : residency.SetWindows([b]);
            recorded = Assert.IsType<MapRenderBuildReceipt>(residency.LastBuildReceipt);
            Assert.Equal(newerEnded ? next.Epoch : proposal.Epoch, recorded.Epoch);
        }
        finally
        {
            release.TrySetResult();
            await worker;
        }
        residency.ObserveBuildChargeForTests = null;
        residency.Lifetime.ObserveCpuForTests = null;
        residency.Update();
        var latest = Assert.IsType<MapRenderBuildReceipt>(residency.LastBuildReceipt);
        if (newerEnded) Assert.Equal(recorded, latest);
        else
        {
            Assert.Equal(proposal.Epoch, latest.Epoch);
            Assert.Equal(MapRenderBuildEnd.Superseded, latest.End);
            Assert.True(latest.PeakLeaseBytes > recorded.PeakLeaseBytes);
        }
    }

    [Fact]
    public void UploadReceipt_CountsTheOverlapWithARetiringUpload()
    {
        var lifetime = new MapRenderLifetime();
        var admission = new MapRenderAdmission(new(), lifetime);
        var demand = new SceneUploadDemand("mesh", 0, 0, 128, 0, 0);
        using var previous = admission.TryReserve(demand)!;
        previous.Claim(demand);
        previous.Retiring();
        lifetime.ObserveCpuForTests = _ =>
        {
            lifetime.ObserveCpuForTests = null;
            previous.Released();
        };
        var progress = new MapRenderBuildProgress(1, 1);
        using var current = admission.TryReserve(demand, out var capacity, progress);
        Assert.Null(capacity);
        Assert.NotNull(current);
        Assert.Equal(demand.PeakCpuBytes, admission.CpuBytes);
        Assert.Equal(2 * demand.PeakCpuBytes, progress.Finish(MapRenderBuildEnd.Published).PeakUploadCpuBytes);
    }
}
