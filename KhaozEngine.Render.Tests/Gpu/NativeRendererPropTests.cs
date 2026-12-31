using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererPropTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("origin")]
    [InlineData("combined")]
    public void PropsMatchManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool resolves = row is "resolved" or "combined";
        int observed = 0;
        PairedRendererParity.Run(device, "props_" + row, 208, 128, scene => new PropStage(scene, row).Draw, output,
            compareGolden: false, frames: PropStage.Frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
                PointShadows = new PointShadowSettings { FaceResolution = 64 },
            }, compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                Assert.Equal(PropStage.PartCount, PairedHighlights.CompareHulls(managed, native, trace));
                Assert.Equal((2 * PropStage.PartCount, 2), PairedHighlights.CompareOutlines(device, managed, native, trace));
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: frame > 0);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());

                Assert.Equal(PropStage.Instances, native.DrawnInstances);
                Assert.Equal(frame > 0 ? 2 : 0, native.PointShadowedLights);
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(resolves, native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row == "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled, native.EffectiveAmbientOcclusion);
            });
        Assert.Equal(PropStage.Frames, observed);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("glowing panel")]
    [InlineData("glow that blooms")]
    [InlineData("welded facets")]
    public void PropFixturesHoldOnNative(string fixture) =>
        SkinnedFixturePreview.HoldOnNative("prop_" + fixture.Replace(' ', '_'), fixture switch
        {
            "glowing panel" => new MaterialEmissiveGoldenTests(output).Golden3D_GltfEmissive,
            "glow that blooms" => new MaterialEmissiveGoldenTests(output).Emissive_FeedsBloomUnderHdr_Golden,
            "welded facets" => new SilhouetteContinuityGoldenTests()
                .Golden3D_Silhouette_WeldedFacetsStayContinuousAndSceneDepthOccludesThem,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

    // An applied cluster copies the streams that its job finished. Loading its merged mesh works them out again, and
    // the two have to agree in colour, shadow and extruded hull, with narrow indices and with wide ones.
    [NativeRendererCandidateTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void AnAppliedClusterDrawsWhatItsMergedMeshDraws(RendererArm kind)
    {
        using var gpu = OpenCandidate();
        using var preview = new Render3DPreview(gpu.GpuDevice, 208, 128, new ShadowSettings
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
        }, (RendererKind)kind);
        Scene3D scene = preview.Scene;
        scene.Post.UseSmoothPreset();
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Camera.Frame(new Vector3(0f, 1f, 0f), new Vector3(9f, 4f, 7f));
        MeshHandle floor = scene.LoadMesh(MeshPrimitives.Tile(30f, .1f));
        var sources = new Dictionary<string, GltfMesh> { ["ball"] = MeshPrimitives.Sphere(.9f, 60, 90) };
        var placements = Enumerable.Range(0, 14)
            .Select(i => new PropPlacement("ball", i % 5 - 2f, 1f + i / 5 * .8f, i / 5 - 1f, .3f + .04f * i, .7f * i, i)).ToArray();
        using var clusters = new PropClusterRenderer(scene);
        var key = new PropClusterKey("balls", 0, 0, 0);
        byte[] bare = Capture(null);

        foreach ((float cell, bool wide) in new[] { (.2f, false), (0f, true) })
        {
            PropLayer layer = PropLayer.PlacementLayer(placements, new Dictionary<string, MeshHandle>(), 400f)
                .WithHlod(sources, 100f, cell, 0f);
            PropClusterCpuBuild build = clusters.BuildCpu(new PropClusterBuildRequest(key, wide ? 2 : 1,
                new RectArea(-8f, -8f, 8f, 8f), layer, placements));
            clusters.Apply(key, build);
            Assert.Equal(wide, build.MergedMesh!.IndexFormat == GpuIndexFormat.UInt32);

            byte[] applied = Capture(clusters.HandleOf(key)), loaded = Capture(scene.LoadMesh(build.MergedMesh));

            Assert.Equal(loaded, applied);
            Assert.NotEqual(bare, applied);
        }
        CheckValidation(gpu.GpuDevice);

        byte[] Capture(MeshHandle? cluster)
        {
            preview.Capture(target =>
            {
                target.Draw(floor, Matrix4x4.Identity, new Color(.5f, .5f, .45f));
                if (cluster is not { } mesh) return;
                target.Draw(mesh, Matrix4x4.Identity, Color.White);
                target.DrawMeshSilhouette(mesh, Matrix4x4.Identity, new Color(.2f, 1f, .3f), .08f);
            });
            return preview.ReadbackRgba();
        }
    }
}
