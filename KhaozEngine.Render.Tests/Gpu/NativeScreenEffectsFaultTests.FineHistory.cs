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
using KhaozEngine.Tests.Render3D;
using Xunit;
using static KhaozEngine.Render3D.AmbientOcclusionStatus;
using static KhaozEngine.Render3D.TemporalHistoryDetailFallback;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The managed family makes six display images first, so this one is the first the Fine grid adds.
    private const int ManagedFineImage = 7;
    // Managed rebuilds the post and resolve sets over new scene targets before the set of the Fine depth store.
    private const int ManagedStoreSet = 6;

    static readonly (TemporalHistoryDetail, TemporalHistoryDetailFallback) Fine = (TemporalHistoryDetail.Fine, None);
    static readonly (TemporalHistoryDetail, TemporalHistoryDetailFallback) Display = (TemporalHistoryDetail.Display, None);
    static readonly (TemporalHistoryDetail, TemporalHistoryDetailFallback) Refused =
        (TemporalHistoryDetail.Display, CreationFailed);

    [NativeRendererFaultTheory]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 6, "resize")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 5, "display")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 4, "stop")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 3, "resize")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 2, "display")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 1, "stop")]
    [InlineData(TemporalUpscale.Native, DelayImageFailure, 0, "resize")]
    [InlineData(TemporalUpscale.Performance, DelayImageFailure, 0, "display")]
    [InlineData(TemporalUpscale.Native, DelayPipelineFailure, 2, "display")]
    [InlineData(TemporalUpscale.Native, DelayPipelineFailure, 1, "stop")]
    [InlineData(TemporalUpscale.Native, DelayPipelineFailure, 0, "resize")]
    [InlineData(TemporalUpscale.Performance, DelayPipelineFailure, 3, "stop")]
    [InlineData(TemporalUpscale.Performance, DelayPipelineFailure, 0, "display")]
    [InlineData(TemporalUpscale.Native, DelayDescriptorFailure, 1, "resize")]
    [InlineData(TemporalUpscale.Native, DelayDescriptorFailure, 0, "stop")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 7, "resize")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 6, "display")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 5, "stop")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 4, "resize")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 1, "display")]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure, 0, "stop")]
    public void ARefusedFineCreationKeepsDisplayUntilItsHoldEnds(TemporalUpscale preset, byte fault, int beforeLast,
        string release)
    {
        (TemporalHistoryDetail, TemporalHistoryDetailFallback)[] released = release switch
        {
            "display" => [Display], "stop" => [(TemporalHistoryDetail.Display, NoResolve)], _ => [],
        };
        int creation = LastFineCreation(preset, fault) - beforeLast;
        var views = CompareFine(Views);
        Assert.Equal([Display, Display, Refused, Refused, Refused, .. released, Fine, Fine],
            views.Select(view => view.State.Detail));

        List<FineView> Views(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, FineScene.Extent, renderer);
            var fine = new FineScene(rig, preset);
            var post = rig.Scene.Post;
            post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
            fine.Draw();
            fine.Draw();
            post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            if (renderer == RendererKind.Native) fine.Draw(fault, creation);
            else fine.Draw(DelayImageFailure, ManagedFineImage);
            fine.Draw();

            // A resize and a Display request would each release the hold if this view recorded.
            post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
            fine.Refuse(FineScene.Resized);
            post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            fine.Draw();

            if (release == "resize") rig.View = FineScene.Resized;
            if (release == "display") post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
            if (release == "stop") post.Quality.AntiAliasing = AntiAliasing.Off;
            if (release != "resize") fine.Draw();
            post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            post.Quality.AntiAliasing = AntiAliasing.Temporal;
            fine.Draw();
            fine.Draw();
            rig.Close();
            return fine.Views;
        }
    }

    // Found on the device, so a creation the route gains or moves cannot leave the rows above on the wrong one.
    static int LastFineCreation(TemporalUpscale preset, byte fault)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, FineScene.Extent);
        var fine = new FineScene(rig, preset);
        int creation = fine.CreatedBySwitch(fault, TemporalHistoryDetail.Fine);
        // A Display frame came first, so the Fine pipelines are the only ones this frame still had to create.
        if (fault != DelayPipelineFailure)
            while (fine.Refusal(fault, creation) != Refused)
                Assert.InRange(--creation, 1, int.MaxValue);
        rig.Close();
        return creation;
    }

    // What a fused Display resolve allocates for itself over an uncertified and a certified frame: the resolve, the
    // probe, the view and its mode once for each, and one depth store. It makes no image a Fine frame does without.
    private const int DisplayResolveSets = 9;

    [NativeRendererFaultTheory]
    [InlineData(TemporalUpscale.Native, DelayImageFailure)]
    [InlineData(TemporalUpscale.Native, DelayDescriptorFailure)]
    [InlineData(TemporalUpscale.Native, DelayPipelineFailure)]
    [InlineData(TemporalUpscale.Performance, DelayImageFailure)]
    [InlineData(TemporalUpscale.Performance, DelayDescriptorFailure)]
    [InlineData(TemporalUpscale.Performance, DelayPipelineFailure)]
    public void OnlyCreationsOfADisplayFrameRefuseAFineRecord(TemporalUpscale preset, byte fault)
    {
        int requested, shared;
        using (var gpu = OpenForOneRenderer())
        using (var rig = new Rig(gpu, FineScene.Extent))
        {
            var fine = Replaying(rig);
            requested = fine.CreatedBySwitch(fault, TemporalHistoryDetail.Fine, frames: 2);
            shared = fine.CreatedBySwitch(fault, TemporalHistoryDetail.Display, frames: 2);
            rig.Close();
        }
        if (fault == DelayPipelineFailure) Assert.Equal(0, shared);
        if (fault == DelayDescriptorFailure) shared -= DisplayResolveSets;

        using (var gpu = OpenForOneRenderer())
        using (var rig = new Rig(gpu, FineScene.Extent))
        {
            var fine = Replaying(rig);
            var refusals = new List<(TemporalHistoryDetail, TemporalHistoryDetailFallback)?>();
            for (int creation = 1; creation <= requested; creation++)
                // A refused pipeline is asked for again, so the next frame gets past it and loses the one after.
                refusals.Add(fine.Refusal(fault, fault == DelayPipelineFailure ? Math.Min(creation, 2) : creation, frames: 2));
            rig.Close();
            Assert.Equal((shared, requested - shared),
                (refusals.Count(detail => detail is null), refusals.Count(detail => detail == Refused)));
        }

        FineScene Replaying(Rig rig)
        {
            rig.Scene.TemporalResolveEntryForTests = TemporalResolveEntry.Fused;
            return new FineScene(rig, preset) { Replays = true };
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("recorded")]
    [InlineData("refused")]
    [InlineData("unresolved")]
    public void AViewPublishesTheDetailItWasPreparedWith(string outcome)
    {
        var expected = outcome switch
        {
            "recorded" => Fine, "refused" => Refused, _ => (TemporalHistoryDetail.Display, NoResolve),
        };
        Assert.Equal([expected, expected], CompareFine(Views).TakeLast(2).Select(view => view.State.Detail));

        List<FineView> Views(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, FineScene.Extent, renderer);
            var fine = new FineScene(rig, TemporalUpscale.Native);
            var scene = rig.Scene;
            var temporal = scene.Post.Temporal;
            scene.RenderOrigin = new Vector3(128, 0, 0);
            if (outcome == "unresolved") scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            temporal.HistoryDetail = TemporalHistoryDetail.Display;
            fine.Draw();
            fine.Draw();

            temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            var camera = new HandedBackCamera(scene.Camera);
            fine.Submit();
            scene.CameraOverride = camera;
            // Only native returns the origin between the packet and the record. Managed reads the request once.
            camera.HandedBack = () => temporal.HistoryDetail = TemporalHistoryDetail.Display;
            bool native = renderer == RendererKind.Native;
            byte? fault = outcome != "refused" ? null : native ? DelayPipelineFailure : DelayImageFailure;
            fine.DrawSubmitted(fault, native ? 1 : ManagedFineImage);
            Assert.Equal(native ? TemporalHistoryDetail.Display : TemporalHistoryDetail.Fine, temporal.HistoryDetail);
            camera.HandedBack = null;
            scene.CameraOverride = null;

            temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            fine.Draw();
            rig.Close();
            return fine.Views;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(SceneDebugView.None)]
    [InlineData(SceneDebugView.MotionVectors)]
    public void ARefusedStoreTakesTheHistoryItsFrameWasPreparedWith(SceneDebugView refused)
    {
        var views = CompareFine(Views);
        Assert.Equal([Fine, Fine, Fine, Fine, Refused, Refused, Refused], views.Select(view => view.State.Detail));
        // The fourth view is a later one, which leaves the state of its frame alone.
        Assert.Equal([false, true, true, true, false, true, true], views.Select(view => view.State.Temporal.HistoryValid));
        Assert.Equal(TemporalResetReason.HistoryDetail, views[4].State.Temporal.LastReset);
        Assert.True(views[4].State.UploadBytes < views[2].State.UploadBytes);

        List<FineView> Views(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, FineScene.Extent, renderer);
            var fine = new FineScene(rig, TemporalUpscale.Performance);
            for (int i = 0; i < 3; i++) fine.Draw();
            fine.DrawLater();
            rig.Scene.DebugView = refused;
            fine.Draw(DelayDescriptorFailure, renderer == RendererKind.Native ? 1 : ManagedStoreSet);
            rig.Scene.DebugView = SceneDebugView.None;
            fine.Draw();
            fine.Draw();
            rig.Close();
            return fine.Views;
        }
    }

    private const int NativeOcclusionImage = 9, ManagedOcclusionImage = 10;

    [NativeRendererFaultTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AFrameThatLosesOcclusionRecordsWhatIsLeft(bool history, bool keepsFine)
    {
        var views = CompareFine(Views);
        var recorded = views.TakeLast(6).ToArray();
        Assert.Equal([ResourceUnavailable, ResourceUnavailable, ResourceUnavailable, Active, Active, Active],
            recorded.Select(view => view.State.Occlusion));
        var kept = keepsFine ? Fine : Refused;
        Assert.Equal([kept, kept, kept, Fine, Fine, Fine], recorded.Select(view => view.State.Detail));
        Assert.Equal([keepsFine, true, true, false, true, true], recorded.Select(view => view.State.Temporal.HistoryValid));
        Assert.Equal(keepsFine ? TemporalResetReason.FirstFrame : TemporalResetReason.HistoryDetail,
            recorded[0].State.Temporal.LastReset);
        Assert.Equal(TemporalResetReason.Resize, recorded[3].State.Temporal.LastReset);

        List<FineView> Views(RendererKind renderer)
        {
            bool native = renderer == RendererKind.Native;
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, FineScene.Extent, renderer);
            var fine = new FineScene(rig, TemporalUpscale.Performance);
            var post = rig.Scene.Post;
            post.Hdr.Enabled = true;
            if (!history) post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
            fine.Draw();
            fine.Draw();
            // The later view replaces the scene targets, so the Fine store asks for a set while the history is valid.
            if (history) fine.DrawLater();

            post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            post.AmbientOcclusion.Enabled = true;
            // Replaced scene targets come before the occlusion images.
            int image = !history ? 1 : native ? NativeOcclusionImage : ManagedOcclusionImage;
            for (int i = 0; i < image; i++) rig.Control(DelayImageFailure);
            if (keepsFine) fine.Draw();
            else fine.Draw(DelayDescriptorFailure, native || !history ? 1 : ManagedStoreSet);
            fine.Draw();
            fine.Draw();
            rig.View = FineScene.Resized;
            for (int i = 0; i < 3; i++) fine.Draw();
            rig.Close();
            return fine.Views;
        }
    }

    static List<FineView> CompareFine(Func<RendererKind, List<FineView>> views)
    {
        var native = views(RendererKind.Native);
        var managed = views(RendererKind.Managed);
        for (int i = 0; i < native.Count; i++)
        {
            bool losesOcclusion = native[i].State.Occlusion == ResourceUnavailable
                && (i == 0 || native[i - 1].State.Occlusion != ResourceUnavailable);
            if (losesOcclusion) Assert.Equal(WithoutOcclusion(managed[i].Packet), WithoutOcclusion(native[i].Packet));
            else Assert.Equal(managed[i].Digest, native[i].Digest);
        }
        Assert.Equal(managed.Select(view => view.State), native.Select(view => view.State));
        Assert.Equal(managed.Select(view => view.Pixels), native.Select(view => view.Pixels));
        return native;
    }

    // Managed sizes its occlusion images before it writes the packet, so a frame that loses them no longer asks. Native
    // meets the refusal while it records, after a packet that still does. Everything else of that packet must match.
    static byte[] WithoutOcclusion(byte[] packet)
    {
        var rest = new List<byte>();
        foreach (var block in NativeFrameSettingsTests.Blocks(packet))
        {
            var kind = (khaoz_render_block_kind)block.kind;
            if (kind == khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_AMBIENT_OCCLUSION) continue;
            var payload = packet.AsSpan((int)block.offset, (int)block.size);
            if (kind == khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES)
                MemoryMarshal.AsRef<khaoz_render_required_features>(payload).bits &=
                    ~(1UL << ((int)NativeRendererFeature.AmbientOcclusion - 1));
            if (kind == khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS)
            {
                ref var temporal = ref MemoryMarshal.AsRef<khaoz_render_temporal_settings>(payload);
                temporal.ao_radius = temporal.ao_strength = 0;
            }
            rest.AddRange(BitConverter.GetBytes(block.kind));
            rest.AddRange(payload);
        }
        return [.. rest];
    }

    readonly record struct FineState((TemporalHistoryDetail, TemporalHistoryDetailFallback) Detail,
        AmbientOcclusionStatus Occlusion, bool Readable, int DrawCalls, long UploadBytes, TemporalDiagnostics Temporal);

    readonly record struct FineView(FineState State, ulong? Digest, byte[] Packet, byte[] Pixels);

    /// <summary>Tells when the renderer returns the origin the camera had before a view was prepared.</summary>
    sealed class HandedBackCamera(IsoCamera3D inner) : IIsoCamera3D, IRenderOriginAware
    {
        Vector3 _origin;

        internal Action? HandedBack { get; set; }

        public Vector3 RenderOrigin
        {
            get => _origin;
            set
            {
                bool returned = value == Vector3.Zero && _origin != value;
                _origin = inner.RenderOrigin = value;
                if (returned) HandedBack?.Invoke();
            }
        }

        public Matrix4x4 View => inner.View;
        public Matrix4x4 Projection => inner.Projection;
        public Matrix4x4 ViewProjection => inner.ViewProjection;
        public Matrix4x4 AbsoluteViewProjection => inner.AbsoluteViewProjection;
        public Vector3 Eye => inner.Eye;
        public Vector3 Forward => inner.Forward;
        public bool WorldToScreen(Vector3 world, int width, int height, out Vector2 pixel) =>
            inner.WorldToScreen(world, width, height, out pixel);
    }

    sealed class FineScene
    {
        internal const int Extent = 48, Resized = 40;
        readonly Rig _rig;
        readonly Action<int> _stage;
        int _frame;

        internal FineScene(Rig rig, TemporalUpscale preset)
        {
            _rig = rig;
            NativeRendererResolveTests.Resolving(rig.Scene, preset, fine: true);
            rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            if (rig.Renderer == RendererKind.Managed) rig.Scene.EnableManagedFrameDigestCapture();
            _stage = NativeRendererResolveTests.Stage(rig.Scene);
        }

        internal List<FineView> Views { get; } = [];

        /// <summary>Whether every frame also samples the counts and shows a resolve view.</summary>
        internal bool Replays { get; init; }

        internal void Draw(byte? fault = null, int creation = 1)
        {
            Submit();
            DrawSubmitted(fault, creation);
        }

        internal void DrawSubmitted(byte? fault = null, int creation = 1)
        {
            _rig.RecordView(fault, creation);
            Keep();
        }

        /// <summary>The creations of the frames that move from the other history grid to this one.</summary>
        internal int CreatedBySwitch(byte fault, TemporalHistoryDetail detail, int frames = 1)
        {
            var post = _rig.Scene.Post.Temporal;
            post.HistoryDetail = detail == TemporalHistoryDetail.Fine ? TemporalHistoryDetail.Display : TemporalHistoryDetail.Fine;
            for (int i = 0; i < 3; i++) Draw();
            post.HistoryDetail = detail;
            return _rig.Created(fault, () =>
            {
                for (int i = 0; i < frames; i++) Draw();
            });
        }

        /// <summary>The detail of the Fine frame that met this refusal, or null when its record was refused.</summary>
        internal (TemporalHistoryDetail, TemporalHistoryDetailFallback)? Refusal(byte fault, int creation, int frames = 1)
        {
            var post = _rig.Scene.Post.Temporal;
            post.HistoryDetail = TemporalHistoryDetail.Display;
            for (int i = 0; i < 3; i++) Draw();
            post.HistoryDetail = TemporalHistoryDetail.Fine;
            for (int i = 0; i < frames; i++)
            {
                Submit();
                if (!_rig.TryRecordView(i == 0 ? fault : null, creation)) return null;
                Keep();
            }
            return Views[^1].State.Detail;
        }

        internal void DrawLater()
        {
            _rig.View = Resized;
            _rig.RecordView();
            _rig.View = Extent;
            Keep();
        }

        /// <summary>A frame the native renderer refuses. The managed control prepares it and never draws it.</summary>
        internal void Refuse(int view)
        {
            _rig.View = view;
            if (_rig.Scene.LastFrameRenderer == RendererKind.Native) _rig.RecordRefused(FailNextImageCreation, _ => _stage(_frame++));
            else
            {
                Submit();
                _rig.Scene.PrepareFrame(view, view);
            }
            _rig.View = Extent;
        }

        internal void Submit()
        {
            _rig.Scene.Begin();
            _stage(_frame++);
            if (!Replays) return;
            _rig.Scene.DebugView = SceneDebugView.Shimmer;
            _rig.Scene.RequestTemporalCounts();
        }

        void Keep()
        {
            var scene = _rig.Scene;
            bool native = _rig.Renderer == RendererKind.Native;
            var detail = (scene.TemporalHistoryDetailInEffect, scene.TemporalHistoryDetailFallback);
            bool readable = scene.ResolvedLastRenderForTests && !native
                && scene.TemporalResolveRendererForTests!.LastUniforms.Jitter.W > 0;
            if (native)
            {
                var temporal = PairedResolveState.Temporal(scene);
                Assert.Equal(detail, ((TemporalHistoryDetail)temporal.history_detail, (TemporalHistoryDetailFallback)temporal.detail_fallback));
                if (PairedResolveState.Recorded(scene) is { } resolve)
                {
                    readable = resolve.history_readable != 0;
                    Assert.Equal(detail, ((TemporalHistoryDetail)resolve.history_detail, (TemporalHistoryDetailFallback)resolve.detail_fallback));
                }
            }
            Views.Add(new(new(detail, scene.EffectiveAmbientOcclusion, readable, scene.LastFrameStats.DrawCalls,
                    scene.LastFrameStats.InstanceUploadBytes, scene.LastTemporalDiagnostics),
                native ? scene.LastNativePacketDigest : scene.LastManagedPacketDigest,
                (native ? scene.LastNativeFramePacket : scene.LastManagedFramePacket).ToArray(), _rig.Pixels()));
        }
    }
}
