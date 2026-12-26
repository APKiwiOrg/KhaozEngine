using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.MapDoc.NativeMapResidentInventoryTests;

namespace KhaozEngine.Tests.MapDoc;

[Collection("NativeDeviceLifecycle")]
[Trait("Issue", "1650")]
public sealed partial class NativeMapPlanReuseTests(ITestOutputHelper output)
{
    [Fact]
    public void SlidingWindows_SharePayloadAndPublishTheFullBuildsBindingsInOrder()
    {
        using var fixture = CombinedFixture();
        var a = Window(-3, 3); var b = Window(-2, 4); var c = Window(-4, 5);
        var state = State(fixture, a, b);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
        using var rebuild = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
        using var single = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        ResidencyFixture.Complete(rebuild, scheduler);
        ResidencyFixture.Complete(single, scheduler);
        long singlePeak = single.Lifetime.CpuBytes;
        single.Lifetime.ObserveCpuForTests = bytes => singlePeak = Math.Max(singlePeak, bytes);
        single.SetWindows([c]);
        ResidencyFixture.Complete(single, scheduler);

        var original = residency.AcceptedPlans.Single(plan => plan.Key.ScopeDigest == b.Digest);
        var originalParts = original.Resources.Select(resource => (resource.Reference, Handle(residency, resource.Reference))).ToArray();
        Assert.Contains(original.Resources, resource => resource.Payload is MapFoliageResource);
        long peak = residency.Lifetime.CpuBytes;
        long baselinePeak = rebuild.Lifetime.CpuBytes;
        residency.Lifetime.ObserveCpuForTests = bytes => peak = Math.Max(peak, bytes);
        rebuild.Lifetime.ObserveCpuForTests = bytes => baselinePeak = Math.Max(baselinePeak, bytes);
        MapSceneScope[][] shifts = [[b, c], [b, b], [b, a], [a, b]];
        int[] kept = [1, 1, 1, 2];
        for (int i = 0; i < shifts.Length; i++)
        {
            var before = ResidencyFixture.Draw(residency);
            residency.SetWindows(shifts[i]);
            scheduler.RunAll();
            Assert.Equal(before.Draws, ResidencyFixture.Draw(residency).Draws);
            var decode = (i & 1) == 0 ? new GltfDecodeLimits() : null;
            rebuild.RequestReplacement(state with { Windows = shifts[i], DecodeLimits = decode });
            ResidencyFixture.Complete(rebuild, scheduler);
            ResidencyFixture.Complete(residency, scheduler);
            var receipt = Assert.IsType<MapRenderBuildReceipt>(residency.LastBuildReceipt);
            Assert.Equal(MapRenderBuildEnd.Published, receipt.End);
            Assert.Equal(shifts[i].DistinctBy(scope => scope.Digest).Count(), receipt.Areas);
            Assert.Equal(kept[i], receipt.KeptAreas);
            if (receipt.KeptAreas == receipt.Areas) Assert.Equal(0, receipt.PeakPreparedBytes);
            Assert.Equal(0, rebuild.LastBuildReceipt!.KeptAreas);
            EqualWitness(rebuild.CurrentTransition.AcceptedWitness!, residency.CurrentTransition.AcceptedWitness!);
            EqualRecording(ResidencyFixture.Draw(rebuild), ResidencyFixture.Draw(residency));

            var bound = residency.AcceptedPlans.Single(plan => plan.Key.ScopeDigest == b.Digest);
            Assert.Same(original.Inventory, bound.Inventory);
            Assert.Same(original.Input, bound.Input);
            Assert.Equal(originalParts.Select(part => part.Item2), bound.Resources.Select(resource => Handle(residency, resource.Reference)));
            Assert.All(originalParts, part => Assert.False(residency.TryGetHandle(part.Reference, out _)));
            Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
            if (i == 0)
            {
                Assert.InRange(peak, receipt.StartingCpuBytes!.Value, singlePeak);
                Assert.True(peak < baselinePeak);
                Assert.True(receipt.PeakPreparedBytes < rebuild.LastBuildReceipt.PeakPreparedBytes);
                Assert.Equal(single.LastBuildReceipt!.PeakPreparedBytes, receipt.PeakPreparedBytes);
                output.WriteLine($"Two-window replacement CPU peak {baselinePeak} before, {peak} after, single fresh area {singlePeak}.");
            }
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("source generation")]
    [InlineData("closure")]
    [InlineData("extents")]
    [InlineData("policy")]
    [InlineData("decode limit")]
    [InlineData("asset limit")]
    [InlineData("scope query limit")]
    [InlineData("scene limit")]
    [InlineData("invalidate")]
    [InlineData("clear")]
    public void ChangedPreparationInput_RebuildsTheArea(string input)
    {
        using var fixture = ResidencyFixture.Foliage();
        var state = fixture.FoliageState();
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var original = Assert.Single(residency.AcceptedPlans);
        using var anotherClosure = ResidencyFixture.Foliage();
        if (input == "invalidate")
            residency.Invalidate(state, new(null, null, [], [], [], [], MapNativeInvalidation.Foliage));
        else
        {
            if (input == "source generation") fixture.Document.Bounds.MaxX += 1;
            if (input == "clear") MapFoliageRenderCache.For(original.FoliageContext).Clear();
            var scope = Assert.Single(state.Windows);
            var proposal = input switch
            {
                "source" => state with { Source = state.Source.WithRenderExtents(state.Extents).Source! },
                "source generation" => fixture.FoliageState(),
                "closure" => anotherClosure.FoliageState(),
                "extents" => state with { Extents = MapRenderExtentValidator.Validate(state.Closure, state.Source.RequiredAssetIds, new(new())).Proofs! },
                "policy" => state with { Policy = ResidencyFixture.Policy(radius: 37, foliage: state.Policy.Foliage) },
                "decode limit" => state with { DecodeLimits = new(MaxPeakBytes: new GltfDecodeLimits().MaxPeakBytes * 2) },
                "asset limit" => state with { AssetLimits = new() },
                "scope query limit" => state with { Windows = [scope with { Surfaces = scope.Surfaces with
                    { Limits = scope.Surfaces.Limits with { MaxPageReads = scope.Surfaces.Limits.MaxPageReads + 1 } } }] },
                "scene limit" => fixture.StateWithLimits(state.Source.Data.Limits with
                    { MaxPreparedBytes = state.Source.Data.Limits.MaxPreparedBytes + 1 }, scope) with { Policy = state.Policy },
                "clear" => state,
                _ => throw new ArgumentOutOfRangeException(nameof(input))
            };
            residency.RequestReplacement(proposal);
        }
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(0, residency.LastBuildReceipt!.KeptAreas);
        Assert.NotSame(original.Inventory, Assert.Single(residency.AcceptedPlans).Inventory);
    }

    [Fact]
    public void RefusedUpload_PreservesTheAcceptedBindingAndReleasesTheProposal()
    {
        using var fixture = ResidencyFixture.Placement();
        var (state, b, c) = PlacementWindows(fixture);
        var scheduler = new ResidencyScheduler();
        var device = new ResidencyDevice();
        var budgets = new MapRenderBudgets(MaxInFlightUploadCpuBytes: device.UploadCpuBytes);
        using var residency = new MapRenderResidency(state, device, budgets, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var accepted = residency.CurrentTransition.AcceptedWitness;
        var draws = ResidencyFixture.Draw(residency);
        var before = residency.Lifetime.CpuBytes;
        device.UploadCpuBytes++;
        residency.SetWindows([b, c]);
        scheduler.RunAll();
        var refusal = residency.Update().Transition;
        Assert.Equal(MapSceneStatus.CapacityExceeded, refusal.Status);
        Assert.Equal(nameof(MapRenderBudgets.MaxInFlightUploadCpuBytes), refusal.Capacity?.LimitName);
        Assert.Equal(accepted, refusal.AcceptedWitness);
        Assert.Equal(MapRenderBuildEnd.Refused, residency.LastBuildReceipt!.End);
        Assert.Equal(1, residency.LastBuildReceipt.KeptAreas);
        EqualRecording(draws, ResidencyFixture.Draw(residency));
        residency.AssetCache.Trim();
        Assert.Equal(before, residency.Lifetime.CpuBytes);
    }

    [Fact]
    public void FreshAreaCapacityRefusal_LeavesTheKeptAreaAccepted()
    {
        using var fixture = CombinedFixture();
        var b = Window(-2, 4); var c = Window(-4, 5);
        var state = State(fixture, b);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var before = ResidencyFixture.Draw(residency);
        long held = residency.Lifetime.CpuBytes;
        var refusedScope = c with { Surfaces = c.Surfaces with { Limits = c.Surfaces.Limits with { MaxCandidatePatches = 0 } } };
        residency.SetWindows([b, refusedScope]);
        scheduler.RunAll();
        var refused = residency.Update().Transition;
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Status);
        Assert.Equal("MaxCandidatePatches", refused.Capacity?.LimitName);
        Assert.Equal(MapRenderBuildEnd.Refused, residency.LastBuildReceipt!.End);
        Assert.Equal(1, residency.LastBuildReceipt.KeptAreas);
        EqualRecording(before, ResidencyFixture.Draw(residency));
        Assert.Equal(held, residency.Lifetime.CpuBytes);
        residency.SetWindows([b, c]);
        ResidencyFixture.Complete(residency, scheduler);
    }

    [Fact]
    public void RebindingAKeptArea_ChargesOnlyTheLiveViewAndPreservesAnExactFit()
    {
        using var fixture = ResidencyFixture.Placement();
        for (int i = 2; i <= 5; i++)
            fixture.Document.Placements.Add(new MapPlacement { Id = $"next-{i}", AssetId = "prop-a",
                Kind = "cosmetic", NumericId = i, X = 20, Z = i - 2, Y = 0 });
        var b = ResidencyFixture.Window();
        var c = ResidencyFixture.Window(18, 24);
        var state = fixture.State(b);
        var scheduler = new ResidencyScheduler();
        long required = 0;
        using (var reference = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler))
        {
            ResidencyFixture.Complete(reference, scheduler);
            RepeatBinding(reference);
            reference.ObserveBuildChargeForTests = (live, held) =>
                required = Math.Max(required, reference.Lifetime.CpuBytes - held + live);
            reference.SetWindows([b, c]);
            scheduler.RunAll();
            required = Math.Max(required, reference.Lifetime.CpuBytes);
            reference.Lifetime.ObserveCpuForTests = bytes => required = Math.Max(required, bytes);
            ResidencyFixture.Complete(reference, scheduler);
        }
        var budgets = new MapRenderBudgets(MaxResidentCpuBytes: required);
        using var exact = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, budgets, scheduler);
        ResidencyFixture.Complete(exact, scheduler);
        RepeatBinding(exact);
        exact.SetWindows([b, c]);
        ResidencyFixture.Complete(exact, scheduler);
        Assert.Equal(1, exact.LastBuildReceipt!.KeptAreas);
        Assert.Equal(MapRenderInventoryAudit.ResidentBytes(exact, [state], exact.AcceptedPlans), exact.Lifetime.CpuBytes);

        using var shortByOne = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 },
            budgets with { MaxResidentCpuBytes = required - 1 }, scheduler);
        ResidencyFixture.Complete(shortByOne, scheduler);
        RepeatBinding(shortByOne);
        var accepted = shortByOne.CurrentTransition.AcceptedWitness;
        shortByOne.SetWindows([b, c]);
        scheduler.RunAll();
        for (int i = 0; i < 16 && shortByOne.CurrentTransition.Status == MapSceneStatus.Incomplete; i++)
            shortByOne.Update();
        var refused = shortByOne.CurrentTransition;
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Status);
        Assert.Equal(nameof(MapRenderBudgets.MaxResidentCpuBytes), refused.Capacity?.LimitName);
        Assert.Equal(required, refused.Capacity!.Requested);
        Assert.Equal(required - 1, refused.Capacity.Allowance);
        Assert.Equal(accepted, refused.AcceptedWitness);

        void RepeatBinding(MapRenderResidency residency)
        {
            var resources = Assert.Single(residency.AcceptedPlans).PayloadResources;
            Assert.NotEmpty(resources);
            Assert.DoesNotContain(resources, resource => resource.Payload is MapFoliageResource);
            long pendingBinding = 1024L + 128L * resources.Count;
            long payload = residency.Lifetime.CpuBytes;
            for (int i = 0; i < 10; i++)
            {
                long before = residency.Lifetime.CpuBytes;
                residency.SetWindows([b]);
                scheduler.RunAll();
                Assert.Equal(before + pendingBinding, residency.Lifetime.CpuBytes);
                ResidencyFixture.Complete(residency, scheduler);
                Assert.Equal(1, residency.LastBuildReceipt!.KeptAreas);
                Assert.Equal(payload + 1024, residency.Lifetime.CpuBytes);
                Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
            }
        }
    }

    [Fact]
    public void SamePinnedGeneration_RereadsTheManifestBeforePublishing()
    {
        using var fixture = ResidencyFixture.Placement();
        string directory = NativeSceneFixtures.TempDirectory();
        try
        {
            MapDocumentFile.SaveTiled(fixture.Document, directory);
            using var document = MapDocumentSource.OpenTiled(directory);
            var captured = MapSceneSource.Capture(document, fixture.Closure).Source!;
            var proofs = MapRenderExtentValidator.Validate(fixture.Closure, captured.RequiredAssetIds, new(new())).Proofs!;
            var state = new MapRenderSourceState(captured.WithRenderExtents(proofs).Source!, fixture.Closure, proofs,
                ResidencyFixture.Policy(), [ResidencyFixture.Window()]);
            var scheduler = new ResidencyScheduler();
            using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 }, null, scheduler);
            ResidencyFixture.Complete(residency, scheduler);
            var before = ResidencyFixture.Draw(residency);
            File.AppendAllText(Path.Combine(directory, MapTiledFile.ManifestName), "\n");
            residency.SetWindows(state.Windows);
            scheduler.RunAll();
            Assert.Equal(MapSceneStatus.Stale, residency.Update().Transition.Status);
            EqualRecording(before, ResidencyFixture.Draw(residency));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("queued", false)]
    [InlineData("building", false)]
    [InlineData("built", false)]
    [InlineData("uploading", false)]
    [InlineData("queued", true)]
    [InlineData("building", true)]
    [InlineData("built", true)]
    [InlineData("uploading", true)]
    public async Task AbandoningAProposal_ReleasesItsReadersAndNeverReusesUnpublishedWork(string stage, bool dispose)
    {
        using var fixture = ResidencyFixture.Placement();
        var (state, b, c) = PlacementWindows(fixture);
        var scheduler = new ResidencyScheduler();
        var device = new ResidencyDevice { UploadCpuBytes = 0 };
        using var residency = new MapRenderResidency(state, device, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var accepted = residency.CurrentTransition.AcceptedWitness;
        var draws = ResidencyFixture.Draw(residency);
        var replacement = residency.SetWindows([b, c]);
        MapRenderBuildReceipt? cancelled = null;
        long uploadBytes = 0;
        if (stage == "building")
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            residency.ObserveBuildChargeForTests = (_, _) =>
            {
                if (entered.TrySetResult()) release.Task.GetAwaiter().GetResult();
            };
            var worker = Task.Run(scheduler.RunAll);
            try
            {
                Assert.Same(entered.Task, await Task.WhenAny(entered.Task, worker));
                Abandon();
            }
            finally
            {
                release.TrySetResult();
                await worker;
            }
        }
        else if (stage != "queued") scheduler.RunAll();
        if (stage == "uploading")
        {
            device.TransferBytes = long.MaxValue;
            device.UploadCpuBytes = 128;
            long prepared = residency.Lifetime.CpuBytes;
            residency.Update();
            Assert.True(residency.Lifetime.LiveHandles > draws.Resources.Select(r => Handle(residency, r.Reference)).Distinct().Count());
            uploadBytes = residency.Lifetime.CpuBytes - prepared;
        }
        if (stage != "building") Abandon();
        Assert.NotNull(cancelled);
        Assert.Equal(replacement.Epoch, cancelled.Epoch);
        Assert.Equal(MapRenderBuildEnd.Superseded, cancelled.End);
        Assert.Equal(stage != "queued", cancelled.StartingCpuBytes.HasValue);
        Assert.Equal(uploadBytes, cancelled.PeakUploadCpuBytes);
        if (dispose)
        {
            scheduler.RunAll();
            Assert.Equal(0, residency.Lifetime.CpuBytes);
            Assert.Equal(0, residency.Lifetime.GpuBytes);
            Assert.Equal(0, residency.Lifetime.LiveHandles);
        }
        else
        {
            Assert.Equal(accepted, residency.CurrentTransition.AcceptedWitness);
            EqualRecording(draws, ResidencyFixture.Draw(residency));
            device.TransferBytes = 32;
            device.UploadCpuBytes = 0;
            ResidencyFixture.Complete(residency, scheduler);
            Assert.Equal(1, residency.LastBuildReceipt!.KeptAreas);
            Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
        }

        void Abandon()
        {
            residency.ObserveBuildChargeForTests = null;
            if (dispose) residency.Dispose();
            else residency.SetWindows([b, c]);
            cancelled = residency.LastBuildReceipt;
        }
    }

    static (MapRenderSourceState State, MapSceneScope B, MapSceneScope C) PlacementWindows(ResidencyFixture fixture)
    {
        fixture.Document.Placements.Add(new MapPlacement { Id = "next", AssetId = fixture.Document.Placements[0].AssetId,
            Kind = "cosmetic", NumericId = 2, X = 20, Y = 0 });
        var b = ResidencyFixture.Window();
        var c = ResidencyFixture.Window(18, 22);
        return (fixture.State(b), b, c);
    }

    static MapRenderHandle Handle(MapRenderResidency residency, MapResourceReference reference)
    {
        Assert.True(residency.TryGetHandle(reference, out var handle));
        return handle;
    }

    static void EqualRecording(MapDrawSet expected, MapDrawSet actual)
    {
        Assert.Equal(expected.Draws, actual.Draws);
        Assert.Equal(expected.Resources.Select(resource => (resource.Reference, resource.Bounds, resource.PayloadDigest)),
            actual.Resources.Select(resource => (resource.Reference, resource.Bounds, resource.PayloadDigest)));
        var expectedFoliage = expected.Resources.Select(resource => resource.Payload).OfType<MapFoliageResource>().ToArray();
        var actualFoliage = actual.Resources.Select(resource => resource.Payload).OfType<MapFoliageResource>().ToArray();
        Assert.Equal(expectedFoliage.Length, actualFoliage.Length);
        for (int i = 0; i < expectedFoliage.Length; i++)
            Assert.Equal(expectedFoliage[i].Models.SelectMany(model => model.Parts), actualFoliage[i].Models.SelectMany(model => model.Parts));
    }

    static void EqualWitness(MapSceneWitness expected, MapSceneWitness actual)
    {
        Assert.Equal(expected with { Required = actual.Required, Present = actual.Present,
            KnownEmpty = actual.KnownEmpty, Unavailable = actual.Unavailable }, actual);
        Assert.Equal(expected.Required.AsEnumerable(), actual.Required);
        Assert.Equal(expected.Present.AsEnumerable(), actual.Present);
        Assert.Equal(expected.KnownEmpty.AsEnumerable(), actual.KnownEmpty);
        Assert.Equal(expected.Unavailable.AsEnumerable(), actual.Unavailable);
    }
}
