using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Every transparent pass that draws into the model framebuffer leaves the motion attachment exactly as the
/// opaque surface behind it wrote it (TEMPORAL-FOUNDATIONS-DESIGN section 4), and against the base target
/// builds exactly what it always did.</summary>
public sealed class TransparentMotionPipelineTests
{
    static void AssertBlends(FakeGpuResourceFactory factory, Func<FakeGraphicsPipelineRequest, bool> match, int attachments,
        params GpuBlendAttachment[] colours)
    {
        FakeGraphicsPipelineRequest[] built = factory.GraphicsPipelines
            .Where(match).ToArray();
        Assert.Equal(colours.Length, built.Length);
        for (int p = 0; p < built.Length; p++)
        {
            GpuBlendAttachment[] blends = built[p].Description.BlendAttachments;
            Assert.Equal(attachments, blends.Length);
            Assert.Equal(colours[p], blends[0]);
            for (int i = 1; i < blends.Length; i++) Assert.Equal(GpuBlendAttachment.PreserveDestination, blends[i]);
        }
    }

    [Fact]
    public void OnATemporalTargetEveryTransparentPassPreservesTheMotionAttachment()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        GpuBlendAttachment alpha = GpuBlendAttachment.AlphaBlend, additive = GpuBlendAttachment.Additive;

        using (new TexturedBillboardRenderer(device, ModelTargets.Temporal))
            AssertBlends(factory, p => p.ProgramId == "effects.textured-billboard-motion", 4,
                alpha, additive);
        using (new BeamRenderer(device, ModelTargets.Temporal))
            AssertBlends(factory, p => p.ProgramId == "effects.beam-motion", 4, additive);
        using (new TrailRenderer(device, ModelTargets.Temporal))
            AssertBlends(factory, p => p.ProgramId == "effects.trail-motion", 4, additive, alpha);
        using (new OverlayMeshRenderer(device, ModelTargets.Temporal))
            AssertBlends(factory, p => p.ProgramId == "effects.overlay-mesh-motion", 4, alpha);
        using (new SilhouetteRenderer(device, ModelTargets.Temporal))
            AssertBlends(factory, p => p.FragmentGlsl == ShaderSources.SilhouetteMotionFrag, 4, alpha);
    }

    [Fact]
    public void OnTheBaseTargetTheTransparentPassesBuildWhatTheyAlwaysDid()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        GpuBlendAttachment alpha = GpuBlendAttachment.AlphaBlend, additive = GpuBlendAttachment.Additive;

        using (new TexturedBillboardRenderer(device, ModelTargets.Base))
        using (new BeamRenderer(device, ModelTargets.Base))
        using (new TrailRenderer(device, ModelTargets.Base))
        using (new OverlayMeshRenderer(device, ModelTargets.Base))
        using (new SilhouetteRenderer(device, ModelTargets.Base))
        {
            AssertBlends(factory, p => p.ProgramId == "effects.textured-billboard", 3,
                alpha, additive);
            AssertBlends(factory, p => p.ProgramId == "effects.beam", 3, additive);
            AssertBlends(factory, p => p.ProgramId == "effects.trail", 3, additive, alpha);
            AssertBlends(factory, p => p.ProgramId == "effects.overlay-mesh", 3, alpha);
            AssertBlends(factory, p => p.FragmentGlsl == ShaderSources.SilhouetteFrag, 3, alpha);
            Assert.All(factory.GraphicsPipelines.Where(p => p.Program is null), p =>
                Assert.DoesNotContain("oMotion", p.FragmentGlsl, StringComparison.Ordinal));

            Assert.NotEmpty(factory.ShaderRequests);
            Assert.DoesNotContain(factory.ShaderRequests, r => r.Program?.Id.EndsWith("-motion", StringComparison.Ordinal) == true
                || r.FragmentGlsl.Contains("oMotion", StringComparison.Ordinal));
        }
    }
}
