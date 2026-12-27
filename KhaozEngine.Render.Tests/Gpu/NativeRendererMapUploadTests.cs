using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererMapUploadTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("plain")]
    [InlineData("combined")]
    public void AMapThatArrivesInSmallUpdatesMatchesManaged(string row)
    {
        const int frames = 20;
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var stages = new List<MapUploadStage>();
        var fields = new List<(int Anchors, int Shown, int Casting, int Lit)>();
        int observed = 0, drawn = 0;
        PairedRendererParity.Run(device, "map_upload_" + row, MapUploadStage.Width, MapUploadStage.Height, scene =>
            {
                stages.Add(new MapUploadStage(scene, row));
                return stages[^1].Draw;
            }, output, compareGolden: false, frames: frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
                PointShadows = new PointShadowSettings { FaceResolution = 64 },
            }, compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                var (expected, actual) = (stages[0], stages[1]);
                Assert.Equal(expected.Updates, actual.Updates);
                Assert.Equal(expected.Uploads.Select(Publication), actual.Uploads.Select(Publication));
                Assert.Equal((managed.ResidentMaterialTextureBytes, managed.LiveMeshCount), (native.ResidentMaterialTextureBytes, native.LiveMeshCount));
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                var calls = PairedFoliage.Compare(managed, native, trace);
                var (_, casts, runs) = PairedFoliageShadows.Compare(managed, native, trace, output);
                fields.Add((PairedFoliage.CompareAnchors(managed, native, trace), Batches(calls), Batches(casts), runs.Select(run => run.batch_key).Distinct().Count()));
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
                if (!actual.Of("ground").Drawn) return;
                drawn++;
                Assert.Equal(2u, Assert.Single(NativeRendererGroundTests.CompareDraws(managed, native)).instance_count);
                CompareGround(device, managed, native);
            });
        var stage = stages[1];
        Assert.Equal((frames, true), (observed, stage.Released));
        Assert.Equal(stage.LastPublished + MapUploadStage.DrawnFrames - stage.Of("ground").PublishedAt, drawn);
        Assert.True(stage.Uploads.Select(upload => upload.PublishedAt).Distinct().Count() > 2);
        // The weeds alone, then the plants and the hedge with them. The hedge once only casts and once only shows.
        Assert.Equal((0, 1, 1, 1), fields[stage.Of("plants").PublishedAt - 1]);
        int all = stage.LastPublished;
        Assert.Equal([(2, 3, 3, 3), (2, 2, 3, 3), (2, 3, 2, 2), (2, 3, 3, 3)], [fields[all], .. fields.Skip(all + MapUploadStage.OriginMoves + 1).Take(3)]);
        Assert.All(stages.SelectMany(both => both.Uploads), upload => Assert.Equal((1, 1), (upload.Reservation.ReleaseCount, upload.Reservation.DisposeCount)));
        CheckValidation(device);

        static int Batches(khaoz_render_foliage_call[] calls) => calls.Select(call => call.batch_key).Distinct().Count();

        // One scene can meet the fence of a release a frame before the other.
        static (string, int, long) Publication(MapUploadStage.Upload upload) =>
            (upload.Name, upload.PublishedAt, upload.PublishedAt >= 0 && !upload.Drawn ? 0 : upload.Reservation.ReservedBytes);
    }

    [NativeRendererCandidateTheory]
    [InlineData("paint", false)]
    [InlineData("props", false)]
    [InlineData("roofs", false)]
    [InlineData("water", false)]
    [InlineData("foliage", false)]
    [InlineData("origin", false)]
    [InlineData("paint", true)]
    [InlineData("props", true)]
    [InlineData("roofs", true)]
    [InlineData("water", true)]
    [InlineData("foliage", true)]
    [InlineData("origin", true)]
    public void MapFamiliesHoldOnNative(string variant, bool aged) => HoldMap((aged ? "aged_" : "") + variant, scene =>
    {
        var families = new NativeMapGoldenGpuTests(scene);
        if (aged) families.NativeMapFamilies_AgedSceneMatchesFresh(variant);
        else families.NativeMapFamilies_CertifyCompleteAndDetectOmission(variant);
    });

    [NativeRendererCandidateTheory]
    [InlineData("two origins")]
    [InlineData("a lost patch")]
    [InlineData("a water notch")]
    [InlineData("roofs beside a proxy")]
    [InlineData("two focuses")]
    [InlineData("closed water")]
    [InlineData("textured paint")]
    [InlineData("a roof proxy without its shadow")]
    [InlineData("aged roof proxies")]
    public void MapFixturesHoldOnNative(string fixture) => HoldMap(fixture.Replace(' ', '_'), scene =>
    {
        Action run = fixture switch
        {
            "two origins" => new NativeMapGoldenGpuTests(scene).NativeMapOrigin_SameAbsoluteRealizationAcrossRenderOrigins,
            "a lost patch" => new NativeMapGoldenGpuTests(scene).SelectiveFoliagePatchLoss_FailsCompleteSubmissionWhileOtherFoliageRemainsVisible,
            "a water notch" => new NativeMapGoldenGpuTests(scene).NativeMapBoundedWaterClipsTheTransformedNotchInsideAnOtherwiseWetMesh,
            "roofs beside a proxy" => new NativeMapGoldenGpuTests(scene).SeparateRoofs_RemainShadowOnlyAfterAcceptedNonRoofHlodAndMidpoint,
            "two focuses" => new NativeMapSnapshotGpuTests().TwoFocuses_ReusePublishedFoliageAndChangeCutoffAndLodPixels,
            "closed water" => new NativeMapSnapshotGpuTests().ClosedWaterDomain_ActualSinkQueuesNoWater,
            "textured paint" => new NativeMapSnapshotGpuTests().TexturedPaint_ActualSinkReusesItsLeaseAndRefusesUnadmittedReplacement,
            "a roof proxy without its shadow" => new NativeRoofHlodGpuTests(scene).RoofHlod_ShadowOmissionGolden,
            "aged roof proxies" => new NativeRoofHlodGpuTests(scene).RoofHlod_AgedSharedSceneMatchesFresh,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        run();
    });

    [NativeRendererCandidateTheory]
    [InlineData("visible", MapRoofMode.AlwaysVisible, 40)]
    [InlineData("hidden", MapRoofMode.AlwaysHidden, 40)]
    [InlineData("mixed", MapRoofMode.Auto, 40)]
    [InlineData("midpoint", MapRoofMode.AlwaysVisible, 30)]
    public void RoofProxiesHoldOnNative(string state, MapRoofMode mode, float distance) => HoldMap("proxy_" + state, scene =>
        new NativeRoofHlodGpuTests(scene).RoofHlod_VisibilityAndComplementGolden(state, mode, distance));

    void HoldMap(string name, Action<NativeMapGoldenScene> fixture) => SkinnedFixturePreview.HoldOnNative("map_" + name, () =>
    {
        using var scene = new NativeMapGoldenScene();
        fixture(scene);
    }, output);

    // The set is the first one of its scene.
    static void CompareGround(IGpuDevice device, Scene3D managed, Scene3D native)
    {
        var source = MapUploadStage.Ground.GroundMaterial!;
        var slot = new GroundSlot(0, Splat: false);
        var array = managed.TileGroundArrayForTests(new(slot.Index), surface: false);
        var expected = Enumerable.Range(0, source.Layers.Count).SelectMany(layer => Enumerable.Range(0, (int)array.MipLevels).SelectMany(level =>
            GpuReadback.ToRgbaMip(device, array, (uint)level, (uint)layer, Math.Max(1, source.Width >> level), Math.Max(1, source.Height >> level)))).ToArray();
        var texels = new byte[expected.Length];
        native.ReadNativeGround(slot, NativeSceneAssets.GroundPart.Albedo, texels);
        Assert.Equal(expected, texels);
        Assert.Equal(source.Layers[0].AlbedoRgba, texels[..source.Layers[0].AlbedoRgba.Length]);

        var uniforms = MemoryMarshal.AsBytes(TileGroundMaterialConfig.BuildParams(source.Layers, source.BaseSpecularStrength).AsSpan()).ToArray();
        var held = new byte[uniforms.Length];
        native.ReadNativeGround(slot, NativeSceneAssets.GroundPart.Uniforms, held);
        Assert.Equal(uniforms, held);
    }
}
