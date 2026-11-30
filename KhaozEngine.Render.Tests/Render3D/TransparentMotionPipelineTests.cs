using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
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
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        GpuBlendAttachment alpha = GpuBlendAttachment.AlphaBlend, additive = GpuBlendAttachment.Additive;

        using (new TexturedBillboardRenderer(device, ModelTargets.Temporal, retired))
            AssertBlends(factory, p => p.ProgramId == "effects.textured-billboard-motion", 4,
                alpha, additive);
        using (new BeamRenderer(device, ModelTargets.Temporal, retired))
            AssertBlends(factory, p => p.ProgramId == "effects.beam-motion", 4, additive);
        using (new TrailRenderer(device, ModelTargets.Temporal, retired))
            AssertBlends(factory, p => p.ProgramId == "effects.trail-motion", 4, additive, alpha);
        using (new OverlayMeshRenderer(device, ModelTargets.Temporal, retired))
            AssertBlends(factory, p => p.ProgramId == "effects.overlay-mesh-motion", 4, alpha);
        using (new SilhouetteRenderer(device, ModelTargets.Temporal, retired))
            AssertBlends(factory, p => p.ProgramId == "outline.silhouette-motion", 4, alpha);
    }

    [Fact]
    public void OnTheBaseTargetTheTransparentPassesBuildWhatTheyAlwaysDid()
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        GpuBlendAttachment alpha = GpuBlendAttachment.AlphaBlend, additive = GpuBlendAttachment.Additive;

        using (new TexturedBillboardRenderer(device, ModelTargets.Base, retired))
        using (new BeamRenderer(device, ModelTargets.Base, retired))
        using (new TrailRenderer(device, ModelTargets.Base, retired))
        using (new OverlayMeshRenderer(device, ModelTargets.Base, retired))
        using (new SilhouetteRenderer(device, ModelTargets.Base, retired))
        {
            AssertBlends(factory, p => p.ProgramId == "effects.textured-billboard", 3,
                alpha, additive);
            AssertBlends(factory, p => p.ProgramId == "effects.beam", 3, additive);
            AssertBlends(factory, p => p.ProgramId == "effects.trail", 3, additive, alpha);
            AssertBlends(factory, p => p.ProgramId == "effects.overlay-mesh", 3, alpha);
            AssertBlends(factory, p => p.ProgramId == "outline.silhouette", 3, alpha);
            Assert.All(factory.GraphicsPipelines.Where(p => p.Program is null), p =>
                Assert.DoesNotContain("oMotion", p.FragmentGlsl, StringComparison.Ordinal));

            Assert.NotEmpty(factory.ShaderRequests);
            Assert.DoesNotContain(factory.ShaderRequests, r => r.Program?.Id.EndsWith("-motion", StringComparison.Ordinal) == true
                || r.FragmentGlsl.Contains("oMotion", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void RefusedSecondPipelineKeepsBothWorkingBlendsAndCanBeRetried(bool billboard, bool refuseReadiness)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var workingTarget = new RenderResources(device, 8, 8, hdrColor: true);
        using var candidateTarget = new RenderResources(device, 8, 8, hdrColor: true);
        candidateTarget.Resize(8, 8, false, 1, false, true, motion: true, visibility: billboard);
        using var texture = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var billboards = billboard ? new TexturedBillboardRenderer(device, workingTarget.ModelFB.Outputs, retired) : null;
        using var trail = billboard ? null : new TrailRenderer(device, workingTarget.ModelFB.Outputs, retired);
        using var textureSet = billboards?.CreateTextureSet(texture);
        string motionId = billboard ? "effects.textured-billboard-motion" : "effects.trail-motion";
        var refusedBlend = billboard ? GpuBlendAttachment.Additive : GpuBlendAttachment.AlphaBlend;

        FakePipeline[] DrawBlends(IGpuFramebuffer target)
        {
            var bound = new List<FakePipeline>();
            using var commands = new NullGpuCommandList { PipelineBinding = pipeline => bound.Add(Assert.IsType<FakePipeline>(pipeline)) };
            if (billboards is not null)
            {
                billboards.SetViewProj(commands, Matrix4x4.Identity);
                billboards.Draw(commands, [default], target, textureSet!, additive: false);
                billboards.Draw(commands, [default], target, textureSet!, additive: true);
            }
            else
            {
                trail!.SetFrameUniforms(commands, Matrix4x4.Identity);
                trail.Draw(commands, [default], target, TrailBlend.Alpha);
                trail.Draw(commands, [default], target, TrailBlend.Additive);
            }
            return bound.ToArray();
        }

        void Rebuild()
        {
            if (billboards is not null) billboards.SetOutputs(candidateTarget.ModelFB.Outputs, retired);
            else trail!.SetOutputs(candidateTarget.ModelFB.Outputs, retired);
        }

        var working = DrawBlends(workingTarget.ModelFB);
        var workingShaders = factory.ShaderSets.Where(shaders => !shaders.Disposed)
            .ToHashSet<FakeShaderSet>(ReferenceEqualityComparer.Instance);
        var refusal = new InvalidOperationException();
        Exception? RefuseSecondPipeline(GpuPipelineDescription d) => (d.ShaderSet as FakeShaderSet)?.Program?.Id == motionId
            && d.BlendAttachments[0].Equals(refusedBlend) ? refusal : null;
        if (refuseReadiness)
            factory.PipelineReadinessFailure = RefuseSecondPipeline;
        else
            factory.PipelineCreationFailure = RefuseSecondPipeline;
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(Rebuild));
        if (refuseReadiness)
        {
            var candidates = factory.Pipelines.Where(p => p.Request?.Program?.Id == motionId).ToArray();
            Assert.Equal(working.Length, candidates.Length);
            Assert.All(candidates, p => Assert.True(p.Disposed));
        }
        Assert.Equal(working, DrawBlends(workingTarget.ModelFB));
        Assert.All(working, pipeline => Assert.False(pipeline.Disposed));
        Assert.DoesNotContain(factory.Pipelines, pipeline => !pipeline.Disposed && !working.Contains(pipeline));
        Assert.True(workingShaders.SetEquals(factory.ShaderSets.Where(shaders => !shaders.Disposed)));
        Assert.Equal(0, retired.PendingCount);

        factory.PipelineCreationFailure = null;
        factory.PipelineReadinessFailure = null;
        Rebuild();
        var active = DrawBlends(candidateTarget.ModelFB);
        Assert.Equal(working.Length, active.Length);
        Assert.All(active, pipeline =>
        {
            Assert.DoesNotContain(pipeline, working);
            Assert.False(pipeline.Disposed);
            if (refuseReadiness) Assert.True(pipeline.DeviceReady);
            Assert.Equal(motionId, pipeline.Request!.Value.Program!.Id);
        });
        Assert.All(working, pipeline => Assert.False(pipeline.Disposed));
        retired.BeginFrame();
        Assert.All(working, pipeline => Assert.True(pipeline.Disposed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedPrimaryReleaseStillFreesTheOtherTrailResources(bool duringReplacement)
    {
        using var device = new FakeGpuDevice();
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var target = new RenderResources(device, 8, 8, hdrColor: true);
        target.Resize(8, 8, false, 1, false, true, motion: true, visibility: true);
        int buffersBefore = factory.Buffers.Count;
        int texturesBefore = factory.Textures.Count;
        var trail = new TrailRenderer(device, ModelTargets.Temporal, retired);
        trail.SetOutputs(target.ModelFB.Outputs);

        (FakePipeline Additive, FakePipeline Alpha) DrawPair()
        {
            using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { Steps = [] };
            trail.SetFrameUniforms(commands, Matrix4x4.Identity);
            trail.Draw(commands, [default], target.ModelFB, TrailBlend.Additive);
            trail.Draw(commands, [default], target.ModelFB, TrailBlend.Alpha);
            return (Assert.IsType<FakePipeline>(commands.Steps![0].Pipeline),
                Assert.IsType<FakePipeline>(commands.Steps[1].Pipeline));
        }

        var outgoing = DrawPair();
        var failure = new InvalidOperationException();
        outgoing.Additive.OnDispose = () => ThrowTrailDisposalFailure(failure);
        bool disposalAttempted = false;
        try
        {
            var caught = Assert.Throws<InvalidOperationException>(() =>
            {
                if (duringReplacement) trail.SetOutputs(target.ModelFB.Outputs);
                else
                {
                    disposalAttempted = true;
                    trail.Dispose();
                }
            });
            Assert.Same(failure, caught);
            Assert.Contains(nameof(ThrowTrailDisposalFailure), caught.StackTrace);
            Assert.False(outgoing.Additive.Disposed);
            Assert.True(outgoing.Alpha.Disposed);

            if (duringReplacement)
            {
                var active = DrawPair();
                Assert.NotSame(outgoing.Additive, active.Additive);
                Assert.NotSame(outgoing.Alpha, active.Alpha);
                Assert.False(active.Additive.Disposed);
                Assert.False(active.Alpha.Disposed);
                outgoing.Additive.OnDispose = null;
                disposalAttempted = true;
                trail.Dispose();
                Assert.True(outgoing.Additive.Disposed);
                Assert.True(active.Additive.Disposed);
                Assert.True(active.Alpha.Disposed);
            }

            Assert.NotEmpty(factory.ShaderSets);
            Assert.All(factory.ShaderSets, shader => Assert.True(shader.Disposed));
            Assert.NotEmpty(factory.ResourceSets);
            Assert.All(factory.ResourceSets, set =>
            {
                Assert.True(set.Disposed);
                Assert.True(Assert.IsType<FakeResourceLayout>(set.Layout).Disposed);
            });
            var buffers = factory.Buffers.Skip(buffersBefore).ToArray();
            Assert.NotEmpty(buffers);
            Assert.All(buffers, buffer => Assert.True(buffer.Disposed));
            Assert.True(Assert.Single(factory.Textures.Skip(texturesBefore)).Disposed);
            Assert.True(Assert.Single(factory.Samplers).Disposed);
        }
        finally
        {
            outgoing.Additive.OnDispose = null;
            if (!disposalAttempted) trail.Dispose();
            if (!outgoing.Additive.Disposed) outgoing.Additive.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowTrailDisposalFailure(InvalidOperationException failure) => throw failure;
}
