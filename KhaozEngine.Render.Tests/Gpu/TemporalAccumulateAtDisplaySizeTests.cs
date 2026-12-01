using System.Numerics;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Verifies the split's submitted size and certification variants and their compiled reconstruction paths.</summary>
    public sealed class TemporalAccumulateAtDisplaySizeTests
    {
        [Fact]
        public void TheFullProgramValidates() => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert,
            ShaderSources.TemporalAccumulateAtDisplaySizeFrag, "TemporalAccumulateAtDisplaySize");

        [Theory]
        [InlineData(2560, 1440, 2560, 1440, false)]
        [InlineData(3456, 2234, 3342, 2160, true)]   // Native under the default render cap
        [InlineData(2560, 1440, 1707, 960, true)]    // Quality
        [InlineData(1280, 720, 1280, 720, false)]
        public void AFrameUpscalesWhereTheShadersRatioIsAboveOne(int dw, int dh, int iw, int ih, bool upscales)
        {
            var view = new TemporalViewInput(Matrix4x4.Identity, Matrix4x4.Identity);
            TemporalResolveUniforms u = TemporalResolveMath.BuildUniforms(view, null, Vector2.Zero, iw, ih, dw, dh,
                historyValid: false);
            Assert.Equal(upscales, TemporalSplitResolve.Upscales(u));
            Assert.Equal(upscales, u.Jitter.Z > 1f);
        }

        [Theory]
        [InlineData(GpuBackendKind.MetalNative)]
        [InlineData(GpuBackendKind.VulkanNative)]
        [InlineData(GpuBackendKind.Direct3D11Native)]
        public void TheSplitRecordsTheProgramForTheFramesSize(GpuBackendKind backend)
        {
            using var rig = new HeadlessSceneRig(backend);
            rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            rig.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Split;
            using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
            var native = RecordSize(TemporalUpscale.Native, upscales: false);
            var upscale = RecordSize(TemporalUpscale.Performance, upscales: true);
            var nativeAgain = RecordSize(TemporalUpscale.Native, upscales: false);

            Assert.Same(native.Checked.Pipeline, nativeAgain.Checked.Pipeline);
            Assert.Same(native.Certified.Pipeline, nativeAgain.Certified.Pipeline);
            AssertSpecialization(native.Checked.Program, upscale.Checked.Program);
            AssertSpecialization(native.Certified.Program, upscale.Certified.Program);

            ((IGpuPipeline Pipeline, GpuShaderProgram Program) Checked, (IGpuPipeline Pipeline, GpuShaderProgram Program) Certified)
                RecordSize(TemporalUpscale preset, bool upscales)
            {
                rig.Scene.Post.Temporal.Upscale = preset;
                return (CheckDraw(upscales, certified: false), CheckDraw(upscales, certified: true));
            }

            (IGpuPipeline Pipeline, GpuShaderProgram Program) CheckDraw(bool upscales, bool certified)
            {
                commands.Steps!.Clear();
                rig.Frame(commands: commands);
                TemporalResolveRenderer resolve = rig.Scene.TemporalResolveRendererForTests!;
                Assert.Equal(upscales, TemporalSplitResolve.Upscales(resolve.LastUniforms));
                Assert.Equal(certified, resolve.LastVisibilityDecisionSkipped);
                string id = upscales ? "temporal.accumulate" : "temporal.accumulate-display";
                var step = Assert.Single(commands.Steps!, s => (s.Pipeline as FakePipeline)?.Request?.Program?.Id == id);
                var program = ((FakePipeline)step.Pipeline!).Request!.Value.Program!;
                Assert.Equal(certified ? "certified" : "checked", program.Variant);
                return (step.Pipeline!, program);
            }
        }

        // Display reconstruction is the only blend toward a weight-normalized, neighbourhood-clamped colour.
        // Matching that emitted shape keeps helper names and kernel constants free to change.
        static readonly Regex DisplayReconstruction = new(@"(?:mix|lerp)\(\w+, clamp\([\w.]+ / (?:float3\()?max\(");

        static void AssertSpecialization(GpuShaderProgram native, GpuShaderProgram upscale)
        {
            Assert.Matches(DisplayReconstruction, upscale.Fragment.Msl);
            Assert.DoesNotMatch(DisplayReconstruction, native.Fragment.Msl);
            Assert.Matches(DisplayReconstruction, upscale.Fragment.Hlsl);
            Assert.DoesNotMatch(DisplayReconstruction, native.Fragment.Hlsl);
        }

        [Fact]
        public void AnUpscalingSceneNeverBuildsTheProgramForTheDisplaysSize()
        {
            using var rig = new HeadlessSceneRig(GpuBackendKind.MetalNative);
            rig.Scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            rig.Scene.Post.Temporal.Upscale = TemporalUpscale.Quality;
            rig.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Split;
            for (int i = 0; i < 3; i++) rig.Frame();
            Assert.False(rig.Scene.TemporalResolveRendererForTests!.SplitResolveForTests!.AtDisplaySizeBuiltForTests);
            Assert.DoesNotContain(rig.Factory.GraphicsPipelines, p => p.Program?.Id == "temporal.accumulate-display");
        }
    }
}
