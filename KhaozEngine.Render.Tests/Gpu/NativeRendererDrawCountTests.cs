using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererDrawCountTests
{
    const int Width = 64, Height = 48;
    const uint DrawsPerCausticLayer = 3;

    [NativeRendererCandidateTheory]
    [InlineData(ShadowMode.Off)]
    [InlineData(ShadowMode.ShadowMap)]
    public void CausticAndCascadeDrawsCountOnce(ShadowMode shadows)
    {
        using var gpu = OpenCandidate();
        var plain = Count(gpu.GpuDevice, ShadowMode.Off, caustics: false);
        var dark = Count(gpu.GpuDevice, shadows, caustics: false);
        var bright = Count(gpu.GpuDevice, shadows, caustics: true);

        Assert.Equal(shadows != ShadowMode.Off, dark.Cascades != 0);
        Assert.Equal((0u, 1u), (dark.Layers, bright.Layers));
        Assert.Equal((dark.Cascades, dark.Cascades), (dark.Scene - plain.Scene, dark.Recorded - plain.Recorded));
        Assert.Equal((DrawsPerCausticLayer, DrawsPerCausticLayer), (bright.Scene - dark.Scene, bright.Recorded - dark.Recorded));
        CheckValidation(gpu.GpuDevice);
    }

    /// <summary>Counts the draws of the first frame of a box under a sunlit pond.</summary>
    static (uint Scene, uint Recorded, uint Cascades, uint Layers) Count(IGpuDevice device, ShadowMode shadows, bool caustics)
    {
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs,
            new ShadowSettings { Mode = shadows, ShadowMapResolution = 256, ShadowCascadeCount = 2 }, renderer: RendererKind.Native);
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var at = scene.Camera.Target;
        scene.Begin();
        scene.Draw(box, Matrix4x4.CreateTranslation(at));
        scene.DrawWater(new WaterPlane(at.X, at.Y + 1f, at.Z, 4f, look: new WaterLook { UnderwaterCaustics = caustics, SwellAmplitude = 0f }));
        scene.PrepareFrame(Width, Height);
        var results = NativeRendererWaterRefusalTests.LibraryResults(device, scene, target);
        return (results.scene_draw_count, results.recorded_draw_count,
            Diagnostic<khaoz_render_shadow_diagnostics>(scene, KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW).rigid_draw_calls,
            Diagnostic<khaoz_render_water_caustics>(scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS).drawn_planes);
    }

    static T Diagnostic<T>(Scene3D scene, khaoz_render_diagnostic_kind kind) where T : struct
    {
        var bytes = PairedHighlights.Mask(scene, kind);
        return bytes.Length == 0 ? default : MemoryMarshal.Read<T>(bytes);
    }
}
