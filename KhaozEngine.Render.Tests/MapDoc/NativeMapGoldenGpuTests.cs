using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.MapDoc;

[Collection("NativeDeviceLifecycle")]
public sealed class NativeMapGoldenGpuTests(NativeMapGoldenScene scene) : IClassFixture<NativeMapGoldenScene>
{
    [GpuTheory]
    [InlineData("paint")]
    [InlineData("props")]
    [InlineData("roofs")]
    [InlineData("water")]
    [InlineData("foliage")]
    [InlineData("origin")]
    public void NativeMapFamilies_CertifyCompleteAndDetectOmission(string variant)
    {
        var positive = scene.Capture(variant); var evidence = scene.LastEvidence;
        NativeMapGoldenAssertions.Complete(evidence);
        var omitted = scene.Capture(variant, omitFeature: true); var control = scene.LastEvidence;
        NativeMapGoldenAssertions.FeatureVisible(positive, omitted);
        Assert.ThrowsAny<XunitException>(() => NativeMapGoldenAssertions.FeatureVisible(omitted, omitted));
        if (variant == "props")
        {
            Assert.Equal(new[] { 0, 1, 2 }, evidence.Submitted.Where(d => d.Resource.Key.Kind == MapRenderKind.Placement)
                .Select(d => d.Resource.Key.Lod).Distinct().Order());
            Assert.Equal(6, evidence.ColourInstances - control.ColourInstances);
            Assert.DoesNotContain(control.Submitted, d => d.Resource.Key.Kind == MapRenderKind.Placement);
        }
        else if (variant == "roofs")
        {
            Assert.Equal(17, evidence.Lights); Assert.Equal(17, control.Lights);
            var roofs = evidence.Submitted.Where(d => d.Resource.Key.Kind == MapRenderKind.Roof).ToArray(); Assert.Equal(2, roofs.Length);
            Assert.All(roofs, r => { Assert.False((r.Channels & MapDrawChannels.Colour) != 0); Assert.True((r.Channels & MapDrawChannels.Shadow) != 0); });
            Assert.Equal(2, evidence.ShadowOnlyInstances); Assert.Equal(0, control.ShadowOnlyInstances);
            NativeMapGoldenAssertions.HiddenRoofsCast(evidence);
            var receiver = NativeMapGoldenAssertions.GroundRoi(evidence, 4.5f, 3, 6, 4.5f);
            Assert.True(NativeMapGoldenAssertions.Darkened(positive, omitted, receiver) >= 64);
            Assert.Equal(0, NativeMapGoldenAssertions.Darkened(omitted, omitted, receiver));
            var colourRoi = NativeMapGoldenAssertions.GroundRoi(evidence, 1, 1, 1.75f, 1.75f);
            Assert.Equal(0, NativeMapGoldenAssertions.Changed(positive, omitted, colourRoi, 1));
            var visible = scene.Capture(variant, false, false, MapRoofMode.AlwaysVisible, null);
            NativeMapGoldenAssertions.FeatureVisible(visible, positive, colourRoi);
        }
        else if (variant == "water")
        {
            Assert.Contains(evidence.Submitted, d => d.Water.HasValue); Assert.DoesNotContain(control.Submitted, d => d.Water.HasValue);
            var dryNotch = NativeMapGoldenAssertions.GroundRoi(evidence, 3, 3, 5, 5);
            Assert.Equal(0, NativeMapGoldenAssertions.Changed(positive, omitted, dryNotch, 1));
            var wet = NativeMapGoldenAssertions.GroundRoi(evidence, .1f, 1.5f, .9f, 6.5f);
            NativeMapGoldenAssertions.FeatureVisible(positive, omitted, wet);
        }
        else if (variant == "foliage")
        {
            var bindings = evidence.Inventory.Resources.Where(r => r.Payload is MapFoliageResource)
                .SelectMany(r => ((MapFoliageResource)r.Payload).Models).OrderBy(m => m.ModelId).ToArray();
            Assert.Equal(new[] { "A", "B", "C", "D", "E" }, bindings.Select(m => m.ModelId));
            Assert.Equal(new[] { 2, 1, 2, 2, 2 }, bindings.Select(m => m.Parts.Count));
            Assert.Equal(NativeMapGoldenScene.Profiles, bindings.Select(m => m.Motion));
            Assert.Equal(new[] { true, false, true, true, true }, bindings.Select(m => m.CastShadows));
            Assert.NotEmpty(evidence.FoliageUniforms); Assert.Empty(control.FoliageUniforms);
        }
        GoldenCompare.AssertOrUpdate("native-map-" + variant, positive.Rgba, 640, 480);
    }

    [GpuFact]
    public void NativeMapBoundedWaterClipsTheTransformedNotchInsideAnOtherwiseWetMesh()
    {
        var mesh = new GltfMesh(
            [new(new(0, 0, 0), Vector3.UnitY, Vector4.One), new(new(6, 0, 0), Vector3.UnitY, Vector4.One),
                new(new(6, 0, 6), Vector3.UnitY, Vector4.One), new(new(0, 0, 6), Vector3.UnitY, Vector4.One)],
            new uint[] { 0, 2, 1, 0, 3, 2 });
        byte[] full = WaterSurfaceDomain.Encode([new(0, 0), new(6, 0), new(6, 6), new(0, 0), new(6, 6), new(0, 6)]);
        byte[] notch = WaterSurfaceDomain.Encode(
            [new(0, 0), new(6, 2), new(6, 0), new(0, 0), new(6, 2), new(0, 2),
                new(0, 2), new(2, 2), new(2, 6), new(0, 2), new(0, 6), new(2, 6)]);
        var transform = new Matrix4x4(0, 0, -1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, .3f, 6.5f, 1);
        var look = new WaterLook
        {
            WaveSource = WaterWaveSource.Procedural, SwellAmplitude = 0, Opacity = 1,
            ShallowColor = new Color(.05f, .5f, .8f, 1), DeepColor = new Color(.05f, .5f, .8f, 1)
        };
        var bare = scene.Capture("water", true, false, MapRoofMode.AlwaysHidden, null, resolveTemporal: false);
        var uncut = scene.CaptureBounded(mesh, full, transform, look);
        var clipped = scene.CaptureBounded(mesh, notch, transform, look);
        var wet = NativeMapGoldenAssertions.GroundRoi(scene.LastEvidence, 1.5f, 1.4f, 2.1f, 2.1f);
        var dry = NativeMapGoldenAssertions.GroundRoi(scene.LastEvidence, 4.3f, 1.2f, 5.1f, 1.9f);
        NativeMapGoldenAssertions.FeatureVisible(clipped, bare, wet);
        NativeMapGoldenAssertions.FeatureVisible(uncut, bare, dry);
        Assert.Equal(0, NativeMapGoldenAssertions.Changed(clipped, bare, dry, 1));
    }

    [GpuTheory]
    [InlineData("paint")]
    [InlineData("props")]
    [InlineData("roofs")]
    [InlineData("water")]
    [InlineData("foliage")]
    [InlineData("origin")]
    public void NativeMapFamilies_AgedSceneMatchesFresh(string variant)
    {
        // Seed multipart mesh slots so this proof also reaches recycling when run on its own.
        scene.Capture("foliage");
        scene.Capture("props"); scene.Capture("water", omitFeature: true); scene.Capture("origin", farOrigin: true);
        var aged = scene.Capture(variant); var evidence = scene.LastEvidence;
        var fresh = NativeMapGoldenScene.Fresh(variant);
        Assert.Equal(aged.Backend, fresh.Backend); Assert.Equal(aged.Rgba, fresh.Rgba);
        NativeMapGoldenAssertions.Complete(evidence);
    }

    [GpuFact]
    public void NativeMapOrigin_SameAbsoluteRealizationAcrossRenderOrigins()
    {
        var a = scene.Capture("origin"); var ea = scene.LastEvidence;
        var b = scene.Capture("origin", farOrigin: true); var eb = scene.LastEvidence;
        NativeMapGoldenAssertions.OriginPair(a, ea, b, eb);
        var omitted = scene.Capture("origin", omitFeature: true, farOrigin: true);
        NativeMapGoldenAssertions.FeatureVisible(b, omitted);
        var withoutLight = scene.Capture("origin", false, true, MapRoofMode.AlwaysHidden, null, omitFarLight: true);
        var noLight = scene.LastEvidence;
        Assert.Equal(0, noLight.Lights); Assert.DoesNotContain(noLight.Submitted, d => d.Resource.Key.OwnerId == "far-light");
        Assert.ThrowsAny<XunitException>(() => NativeMapGoldenAssertions.OriginPair(a, ea, withoutLight, noLight));
        Assert.ThrowsAny<XunitException>(() => NativeMapGoldenAssertions.OriginPair(withoutLight, noLight, withoutLight, noLight));
    }

    [GpuFact]
    public void SelectiveFoliagePatchLoss_FailsCompleteSubmissionWhileOtherFoliageRemainsVisible()
    {
        scene.Capture("foliage"); NativeMapGoldenAssertions.Complete(scene.LastEvidence);
        var dropped = scene.Capture("foliage", false, false, MapRoofMode.AlwaysHidden, null, omitFoliagePatch: true);
        var evidence = scene.LastEvidence;
        Assert.True(evidence.SubmittedFoliageInstances > 0); Assert.True(evidence.SubmittedFoliagePatches > 0);
        Assert.ThrowsAny<XunitException>(() => NativeMapGoldenAssertions.Complete(evidence));
        var bare = scene.Capture("foliage", omitFeature: true);
        NativeMapGoldenAssertions.FeatureVisible(dropped, bare);
    }

    [GpuFact]
    public void SeparateRoofs_RemainShadowOnlyAfterAcceptedNonRoofHlodAndMidpoint()
    {
        using var setup = NativeMapGoldenSetup.Create("roofs");
        var scheduler = new ResidencyScheduler();
        using var host = new NativeUploadTestScene();
        using var residency = new MapRenderResidency(setup.State, new MapScene3DSink(host.Scene), null, scheduler);
        scheduler.RunAll(); using var view = new NativeMapView(host.Scene, residency); Assert.Equal(0, view.SettleForCapture(1024).Pending);
        var plan = Assert.Single(residency.AcceptedPlans); var cluster = Assert.Single(plan.Inventory.Placements.Clusters);
        Assert.Equal(new[] { "solid" }, cluster.RepresentedIds);
        Assert.DoesNotContain(cluster.RepresentedIds, id => id == "roof-a");
        var area = cluster.Request.Area;
        var focus = new Vector3((area.MinX + area.MaxX) * .5f + (float)cluster.Request.Anchor.X + 30, 0,
            (area.MinZ + area.MaxZ) * .5f + (float)cluster.Request.Anchor.Z);
        var image = scene.Capture("roofs", false, false, MapRoofMode.AlwaysHidden, focus);
        var evidence = scene.LastEvidence;
        var proxy = Assert.Single(evidence.Submitted, d => d.Resource.Key.PartId == "hlod");
        Assert.Equal(.5f, proxy.Rigid!.Value.Dissolve, 4); Assert.Equal(1, proxy.Rigid.Value.DissolveComplement); Assert.False(proxy.Rigid.Value.InvertShadowDissolve);
        Assert.All(evidence.Submitted.Where(d => d.Resource.Key.OwnerId == "solid"), d => Assert.Equal(.5f, d.Rigid!.Value.Dissolve, 4));
        Assert.Equal(2, evidence.ShadowOnlyInstances); NativeMapGoldenAssertions.HiddenRoofsCast(evidence);
        var omitted = scene.Capture("roofs", true, false, MapRoofMode.AlwaysHidden, focus);
        NativeMapGoldenAssertions.FeatureVisible(image, omitted);
    }

    [Theory]
    [InlineData("paint")]
    [InlineData("props")]
    [InlineData("roofs")]
    [InlineData("water")]
    [InlineData("foliage")]
    [InlineData("origin")]
    [InlineData("water-closed")]
    public void NativeMapFamilyInputs_PrepareOnTheCpuWithoutADevice(string variant)
    {
        using var setup = NativeMapGoldenSetup.Create(variant);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(setup.State, new ResidencyDevice(), null, scheduler);
        var acquired = setup.State.Source.Acquire(setup.State.Windows[0]);
        Assert.True(acquired.Witness.CompleteForScope, string.Join("\n", acquired.Findings));
        ResidencyFixture.Complete(residency, scheduler);
        var recorder = new MapDrawRecorder(); residency.Record(setup.Frame, recorder); var inventory = recorder.Snapshot();
        Assert.NotEmpty(inventory.Draws);
        if (variant == "water") Assert.All(residency.AcceptedPlans.SelectMany(p => p.Inventory.Water.Cells).SelectMany(c => c.Regions),
            r => Assert.DoesNotContain(r.Kind, new[] { KhaozEngine.MapDoc.Water.MapWaterRegionKind.Closed, KhaozEngine.MapDoc.Water.MapWaterRegionKind.Unresolved }));
        if (variant == "water-closed") Assert.DoesNotContain(inventory.Draws, d => d.Water.HasValue);
        if (variant == "paint") Assert.Contains(residency.AcceptedPlans.SelectMany(p => p.Inventory.Terrain.Partitions), p => p.PaintId == "partial");
    }
}
