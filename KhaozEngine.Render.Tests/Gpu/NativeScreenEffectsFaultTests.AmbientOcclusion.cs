using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using static KhaozEngine.Render3D.AmbientOcclusionStatus;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    private const byte DelayImageFailure = 110;
    private const byte DelayDescriptorFailure = 111;
    private const byte DelayPipelineFailure = 112;
    private const byte DelayBufferFailure = 114;

    [NativeRendererFaultTheory]
    [InlineData(DelayImageFailure, 1, "first view")]
    [InlineData(DelayImageFailure, 2, "first view")]
    [InlineData(FailNextBufferCreation, 1, "first view")]
    [InlineData(FailNextBufferCreation, 1, "later view")]
    [InlineData(FailNextBufferCreation, 1, "two sizes")]
    [InlineData(DelayDescriptorFailure, 1, "first view")]
    [InlineData(DelayDescriptorFailure, 2, "first view")]
    [InlineData(DelayPipelineFailure, 1, "first view")]
    [InlineData(DelayPipelineFailure, 2, "first view")]
    [InlineData(DelayPipelineFailure, 3, "first view")]
    [InlineData(DelayPipelineFailure, 4, "first view")]
    [InlineData(DelayPipelineFailure, 5, "first view")]
    [InlineData(DelayPipelineFailure, 6, "first view")]
    [InlineData(DelayPipelineFailure, 7, "first view")]
    [InlineData(DelayPipelineFailure, 8, "first view")]
    // The occlusion asks for the programs of both skinning arms, whether a skin is queued or not.
    [InlineData(DelayPipelineFailure, 4, "still view")]
    [InlineData(DelayPipelineFailure, 5, "still view")]
    [InlineData(DelayPipelineFailure, 6, "still view")]
    public void RefusedOcclusionDrawsTheOrdinaryFrameUntilAResize(byte fault, int creation, string refused)
    {
        const int extent = 32, resized = 41;
        bool later = refused == "later view";
        int[] refusals = refused switch { "later view" => [resized], "two sizes" => [extent, resized], _ => [extent] };
        var native = Views(RendererKind.Native);
        var managed = Views(RendererKind.Managed);
        Assert.Equal(managed.Select(view => view.State), native.Select(view => view.State));
        Assert.Equal(managed.Select(view => view.Pixels), native.Select(view => view.Pixels));
        Assert.Equal([Disabled, Disabled, .. Enumerable.Repeat(ResourceUnavailable, refusals.Length * 2), Active, Active],
            native.Select(view => view.State.Status));
        Assert.Equal(refused != "still view", native[2].State.Temporal.HistoryValid);

        List<OcclusionView> Views(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, extent, renderer);
            var occlusion = new OcclusionScene(rig, extent);
            if (refused == "still view") rig.Scene.ForceTemporalForTests = false;
            occlusion.Draw(enabled: false);
            occlusion.Draw(enabled: false);
            foreach (int size in refusals)
            {
                Size(size);
                var failure = occlusion.Refuse(fault, creation, later);
                occlusion.Draw(enabled: true, later: later);
                Assert.Same(failure, rig.Scene.AmbientOcclusionFailure);
            }

            int served = refusals[^1] == extent ? resized : extent;
            Size(served);
            occlusion.Draw(enabled: true);
            Assert.Null(rig.Scene.AmbientOcclusionFailure);
            Assert.Equal(OpaqueAmbientOcclusion.PayloadBytes(served, served), rig.Scene.AmbientOcclusionTextureBytes);
            occlusion.Draw(enabled: true);
            rig.Close();
            return occlusion.Views;

            void Size(int size) => rig.Scene.Post.RenderWidth = rig.Scene.Post.RenderHeight = size;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("request")]
    [InlineData("attachments")]
    public void RefusedOcclusionOutlivesALaterViewThatDoesNotRecord(string release)
    {
        var clock = new NativeGradeFaultTests.FailingClock();
        using var logs = new LogManager(new LoggerOptions
        {
            Clock = clock, Synchronous = true, Sinks = { GpuValidationConsoleLogging.Recent },
        });
        using var logScope = Log.Use(logs);
        var native = Views(RendererKind.Native);
        var managed = Views(RendererKind.Managed);
        Assert.Equal(managed.Select(view => view.State), native.Select(view => view.State));
        Assert.Equal(managed.Select(view => view.Pixels), native.Select(view => view.Pixels));

        List<OcclusionView> Views(RendererKind renderer)
        {
            const int extent = 32;
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, extent, renderer);
            var scene = rig.Scene;
            var occlusion = new OcclusionScene(rig, extent);
            occlusion.Draw(enabled: false);
            clock.Fails = true;
            var failure = occlusion.Refuse(DelayImageFailure, creation: 1);
            clock.Fails = false;

            // A resize and an ended request would each release the hold if this view recorded.
            scene.Post.AmbientOcclusion.Enabled = false;
            scene.Post.RenderWidth = extent * 2;
            scene.DrawBillboard(Vector3.Zero, 1f, Color.White);
            scene.PrepareFrame(extent, extent);
            if (renderer == RendererKind.Native) rig.RefuseLaterView(NativeRendererFeature.DisplayBillboards);
            Assert.Equal(ResourceUnavailable, scene.EffectiveAmbientOcclusion);
            Assert.Same(failure, scene.AmbientOcclusionFailure);
            scene.Post.RenderWidth = extent;

            scene.Post.AmbientOcclusion.RadiusMeters = .7f;
            occlusion.Draw(enabled: true);
            Assert.Equal(ResourceUnavailable, scene.EffectiveAmbientOcclusion);
            Assert.Same(failure, scene.AmbientOcclusionFailure);

            if (release == "request")
            {
                occlusion.Draw(enabled: false);
                Assert.Equal(Disabled, scene.EffectiveAmbientOcclusion);
                Assert.Null(scene.AmbientOcclusionFailure);
            }
            else
                scene.ForceTemporalForTests = false;
            occlusion.Draw(enabled: true);
            Assert.Equal(Active, scene.EffectiveAmbientOcclusion);
            Assert.Null(scene.AmbientOcclusionFailure);
            rig.Close();
            return occlusion.Views;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefusedOcclusionResolvesTheHistoryOfAFrameWithoutIt(bool survives)
    {
        var native = Views(RendererKind.Native);
        var managed = Views(RendererKind.Managed);
        Assert.Equal(managed.Select(view => view.State), native.Select(view => view.State));
        Assert.Equal(managed.Select(view => view.Pixels), native.Select(view => view.Pixels));
        Assert.Equal(managed.Select(view => view.ResolveUniforms), native.Select(view => view.ResolveUniforms));

        var before = survives ? Disabled : Active;
        Assert.Equal([before, before, Disabled, ResourceUnavailable, ResourceUnavailable, Disabled, Active, Active],
            native.Select(view => view.State.Status));
        // A frame keeps its history only when it compares the settings the last one recorded.
        Assert.Equal([false, true, true, survives, true, true, false, true],
            native.Select(view => view.State.Temporal.HistoryValid));
        Assert.Equal(survives ? TemporalResetReason.FirstFrame : TemporalResetReason.AmbientOcclusion,
            native[3].State.Temporal.LastReset);

        List<OcclusionView> Views(RendererKind renderer)
        {
            const int extent = 48;
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, extent, renderer);
            var occlusion = new OcclusionScene(rig, extent);
            NativeRendererResolveTests.Resolving(rig.Scene, TemporalUpscale.Native);
            rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            occlusion.Draw(enabled: !survives);
            occlusion.Draw(enabled: !survives);
            // The later view frees the occlusion images, so the next frame has to ask the device for them.
            occlusion.Draw(enabled: false, later: true);
            occlusion.Refuse(DelayImageFailure, creation: 1);
            occlusion.Draw(enabled: true);
            occlusion.Draw(enabled: false);
            occlusion.Draw(enabled: true);
            occlusion.Draw(enabled: true);
            rig.Close();
            return occlusion.Views;
        }
    }

    // Validation layer 1.3.275 ignores a finished host wait on a timeline semaphore. A second renderer on the same
    // device reuses the memory the first one freed, which that layer reports as a write-after-read hazard.
    static GpuDeviceContext OpenForOneRenderer(byte? arm = null) =>
        arm is { } command ? Rig.OpenArmed(command) : NativeRendererParityTests.OpenCandidate();

    readonly record struct OcclusionState(AmbientOcclusionStatus Status, long TextureBytes, int DrawCalls,
        TemporalDiagnostics Temporal);

    readonly record struct OcclusionView(OcclusionState State, byte[] Pixels, byte[] ResolveUniforms);

    sealed class OcclusionScene
    {
        readonly Rig _rig;
        readonly Action<int> _draw;

        internal OcclusionScene(Rig rig, int extent)
        {
            _rig = rig;
            var post = rig.Scene.Post;
            _draw = NativeRendererAmbientOcclusionTests.Contact(rig.Scene, ortho: false);
            post.Hdr.Enabled = true;
            post.RenderScale = RenderScale.FixedInternal;
            post.RenderWidth = post.RenderHeight = extent;
            rig.Scene.ForceTemporalForTests = true;
        }

        internal List<OcclusionView> Views { get; } = [];

        internal void Draw(bool enabled, Action? arm = null, bool later = false)
        {
            var scene = _rig.Scene;
            scene.Post.AmbientOcclusion.Enabled = enabled;
            if (!later)
            {
                scene.Begin();
                _draw(0);
            }
            arm?.Invoke();
            _rig.RecordView();
            Views.Add(new(new(scene.EffectiveAmbientOcclusion, scene.AmbientOcclusionTextureBytes,
                scene.LastFrameStats.DrawCalls, scene.LastTemporalDiagnostics), _rig.Pixels(), PairedResolveState.Uniforms(scene)));
        }

        internal Exception Refuse(byte fault, int creation, bool later = false)
        {
            Draw(enabled: true, () =>
            {
                for (int i = 0; i < creation; i++) _rig.Control(fault);
            }, later);
            Assert.Equal(ResourceUnavailable, _rig.Scene.EffectiveAmbientOcclusion);
            var failure = _rig.Scene.AmbientOcclusionFailure;
            Assert.NotNull(failure);
            if (_rig.Scene.LastFrameRenderer == RendererKind.Native)
                Assert.Equal(NativeRendererRefusal.RecordGpuFailure, Assert.IsType<NativeRendererException>(failure).Reason);
            return failure;
        }
    }
}
