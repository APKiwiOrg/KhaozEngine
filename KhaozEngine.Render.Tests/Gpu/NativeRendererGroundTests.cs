using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererGroundTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("occluded")]
    [InlineData("origin")]
    [InlineData("ortho")]
    [InlineData("combined")]
    public void GroundMatchesManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int observed = 0;
        TileGroundStage? stage = null;
        PairedRendererParity.Run(device, "ground_" + row, 224, 144, scene => (stage = new TileGroundStage(scene, row)).Draw, output,
            compareGolden: false, frames: TileGroundStage.Frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: Shadows(512), compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                var programs = CompareDraws(managed, native).Select(draw => draw.program).Distinct();
                Assert.Equal(3, programs.Count());
                if (frame == 0) CompareUniforms(native, stage!);
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: frame > 0);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());

                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(row is "resolved" or "combined", native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "occluded" or "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
            });
        Assert.Equal(TileGroundStage.Frames, observed);
        CheckValidation(device);
    }

    // The ground samples the shadow maps through sets of its own, which outlive the maps they were made with.
    [NativeRendererCandidateTheory]
    [InlineData(256, 512)]
    public void GroundReadsTheShadowMapsOfItsOwnFrame(int small, int large)
    {
        (int Resolution, int Cascades, bool Lit)[] visits =
            [(small, 2, false), (large, 3, false), (large, 3, true), (large, 3, true), (small, 2, true), (small, 2, false)];
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int observed = 0;
        PairedRendererParity.Run(device, "ground_shadow_maps", 224, 144, scene =>
        {
            var stage = new TileGroundStage(scene, "maps");
            return frame =>
            {
                // A layout is taken by the frame that begins after its request.
                if (frame + 1 < visits.Length) scene.RequestShadowMapLayout(visits[frame + 1].Resolution, visits[frame + 1].Cascades);
                stage.Draw(frame, visits[frame].Lit);
            };
        }, output, compareGolden: false, frames: visits.Length, compareEveryFrame: true, compareCascadeUploads: true, shadows: Shadows(small),
            compareBeforePixels: (managed, native, _) =>
            {
                var visit = visits[observed++];
                CompareDraws(managed, native);
                Assert.Equal(visit.Cascades, native.LastShadowPassDiagnostics.CascadeCount);
                // Point maps are asked for by the lights of the frame before.
                Assert.Equal(visit.Lit && visits[observed - 2].Lit ? 2 : 0, native.PointShadowedLights);
            });
        Assert.Equal(visits.Length, observed);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(20, 12, 8, 16)]
    [InlineData(32, 32, 1, 1)]
    public void EveryLevelOfEveryGroundLayerEqualsManaged(int width, int height, int surfaceWidth, int surfaceHeight)
    {
        const int layers = 5;
        var noise = new Random(7);
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Native);
        var material = scene.LoadTileGroundMaterial(width, height,
            [.. Enumerable.Range(0, layers).Select(_ => new TileGroundLayerImage
            {
                AlbedoRgba = Noise(width, height), SurfaceRgba = Noise(surfaceWidth, surfaceHeight), NormalMapped = true,
            })], surfaceWidth, surfaceHeight);

        foreach (var (part, across, down) in new[] { (NativeSceneAssets.GroundPart.Albedo, width, height),
                     (NativeSceneAssets.GroundPart.Surface, surfaceWidth, surfaceHeight) })
        {
            var array = scene.TileGroundArrayForTests(material, part == NativeSceneAssets.GroundPart.Surface);
            var sizes = Enumerable.Range(0, (int)array.MipLevels).Select(level => (Width: Math.Max(1, across >> level), Height: Math.Max(1, down >> level))).ToArray();
            var actual = new byte[layers * sizes.Sum(size => size.Width * size.Height * 4)];
            scene.ReadNativeGround(material, part, actual);
            int at = 0;
            for (uint layer = 0; layer < layers; layer++)
                for (uint level = 0; level < sizes.Length; level++)
                {
                    var expected = GpuReadback.ToRgbaMip(device, array, level, layer, sizes[level].Width, sizes[level].Height);
                    Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan(at, expected.Length)), $"{part} layer {layer} level {level} differs");
                    at += expected.Length;
                }
            Assert.Equal(actual.Length, at);
        }
        CheckValidation(device);

        byte[] Noise(int across, int down)
        {
            var texels = new byte[across * down * 4];
            noise.NextBytes(texels);
            return texels;
        }
    }

    static ShadowSettings Shadows(int resolution) => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = resolution, ShadowCascadeCount = 2,
        PointShadows = new PointShadowSettings { FaceResolution = 64 },
    };

    /// <summary>The ground runs native recorded, after holding them to the ones managed draws.</summary>
    static khaoz_render_ground_draw[] CompareDraws(Scene3D managed, Scene3D native)
    {
        const uint kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS;
        var actual = new khaoz_render_ground_draw[native.CopyNativeRecordedDiagnostics(kind, []) / Marshal.SizeOf<khaoz_render_ground_draw>()];
        native.CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(actual.AsSpan()));
        Assert.NotEmpty(actual);
        Assert.Equal(managed.GroundDrawsForTests().Select(draw => (draw.Mesh, draw.Material, (uint)draw.Program + 1, (uint)draw.Instances)),
            actual.Select(draw => (draw.mesh_key, draw.material_key, draw.program, draw.instance_count)));
        return actual;
    }

    static void CompareUniforms(Scene3D native, TileGroundStage stage)
    {
        foreach (var (material, uniforms) in stage.Uniforms)
        {
            var expected = MemoryMarshal.AsBytes(uniforms.AsSpan()).ToArray();
            var actual = new byte[expected.Length];
            native.ReadNativeGround(material, NativeSceneAssets.GroundPart.Uniforms, actual);
            Assert.Equal(expected, actual);
        }
    }
}
