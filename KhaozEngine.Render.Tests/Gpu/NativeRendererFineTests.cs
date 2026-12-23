using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererResolveTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererFineTests(ITestOutputHelper output)
{
    const int Width = 96, Height = 64;

    [NativeRendererCandidateTheory]
    [InlineData(TemporalUpscale.Native)]
    [InlineData(TemporalUpscale.Quality)]
    public void FineHistoryFollowsAStillFenceAndAPan(TemporalUpscale preset)
    {
        using var gpu = OpenCandidate();
        // The pan reads the texels the still frames left in the fine pair, and the outline rebinds the resolve inputs.
        const int still = 6, outlined = 9, frames = 14;
        PairedRendererParity.Run(gpu.GpuDevice, $"fine_fence_{preset}", Width, Height, scene =>
        {
            var fence = Fence(scene, preset);
            return frame =>
            {
                scene.Post.Outline = frame >= outlined;
                fence.DrawOverWall(scene, frame < still ? 0f : (frame - still + 1) * .7f);
            };
        }, output, compareGolden: false, frames: frames, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            Resolved(managed, native, trace);
            Assert.Equal(TemporalHistoryDetail.Fine, native.TemporalHistoryDetailInEffect);
        });
        CheckValidation(gpu.GpuDevice);
    }

    internal static FenceScene Fence(Scene3D scene, TemporalUpscale preset)
    {
        var fence = new FenceScene(Width, Height);
        fence.Stage.Setup(scene, AntiAliasing.Temporal, preset);
        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        scene.RenderOrigin = System.Numerics.Vector3.Zero;
        return fence;
    }
}
