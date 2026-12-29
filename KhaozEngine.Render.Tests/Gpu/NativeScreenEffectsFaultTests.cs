using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed partial class NativeScreenEffectsFaultTests
{
    private const byte ObserveSetupTexture = 55;
    private const byte FailNextImageCreation = 75;
    private const byte FailNextTwoImageCreations = 120;
    private const byte FailNextBufferCreation = 76;
    private const byte FailNextDescriptorAllocation = 106;
    private const byte FailFourthDescriptorAllocation = 109;
    private const byte LimitColorAttachments = 113;

    static readonly Color Orange = new(.8f, .2f, .1f, 1f);
    static readonly Color Blue = new(.1f, .2f, .9f, 1f);
    static readonly byte[] Black = [0, 0, 0, 255];

    [NativeRendererFaultTheory]
    [InlineData(32)]
    public void RefusedTargetReplacementKeepsTheGenerationAndEndsTheCaptureSource(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var scene = rig.Scene;
        scene.Post.BackgroundColor = Orange;
        rig.Record();
        Assert.Equal((byte)204, rig.Pixels()[0]);

        scene.Post.Hdr.Enabled = true;
        rig.RecordRefused(FailNextDescriptorAllocation);

        scene.Post.Hdr.Enabled = false;
        scene.Post.BackgroundColor = Blue;
        scene.ScreenTransition = new CameraDissolve();
        scene.ScreenTransition.Begin();
        rig.Record(fault: FailNextImageCreation);
        Assert.Equal(Black, rig.Pixels()[..4]);
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(FailNextImageCreation)]
    [InlineData(FailNextDescriptorAllocation)]
    public void FailedFieldReplacementKeepsFullQuality(byte fault)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 32);
        rig.Record(Lens(DistortionQuality.Full));
        rig.RecordRefused(fault, Lens(DistortionQuality.Reduced));
        rig.Record(Lens(DistortionQuality.Full), fault);
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(FailFourthDescriptorAllocation)]
    public void RefusedQueueWithdrawalKeepsTheRecordedBindings(byte withdrawalFault)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 32);
        var post = rig.Scene.Post;
        post.Hdr.Enabled = true;
        post.Quantize = true;
        post.Outline = true;
        post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        rig.Record(Lens(DistortionQuality.Full));
        var lens = rig.Pixels();

        rig.RecordRefused(withdrawalFault);
        rig.Record(Lens(DistortionQuality.Full), FailNextDescriptorAllocation);
        Assert.Equal(lens, rig.Pixels());
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(FailNextBufferCreation)]
    [InlineData(FailNextDescriptorAllocation)]
    public void RefusedDecalGrowthKeepsTheRecordedStream(byte fault)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 32);
        rig.Record(Decals(2));
        var recorded = rig.Pixels();
        Assert.True(recorded[16 * 33 * 4] > 200);

        rig.Scene.Post.Hdr.Enabled = fault == FailNextDescriptorAllocation;
        rig.RecordRefused(fault, Decals(20));
        rig.Scene.Post.Hdr.Enabled = false;
        rig.Record(Decals(2), FailNextBufferCreation);
        // The repeat allocated nothing and the refused growth was dropped, so the next growth meets the armed fault.
        rig.RecordRefused(draw: Decals(20));
        Assert.Equal(recorded, rig.Pixels());
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(TemporalUpscale.Native)]
    [InlineData(TemporalUpscale.Performance)]
    public void ARefusedResolveKeepsTheRecordedHistory(TemporalUpscale preset)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        Assert.Equal(Resolve(RendererKind.Managed), Resolve(RendererKind.Native));

        byte[] Resolve(RendererKind renderer)
        {
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            NativeRendererResolveTests.Resolving(scene, preset);
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            scene.Post.Outline = true;
            var stage = NativeRendererResolveTests.Stage(scene);
            int frame = 0;
            for (; frame < 3; frame++) rig.Record(_ => stage(frame));

            // Without the outline the resolve binds the scene color, so its set is the first this record allocates.
            scene.Post.Outline = false;
            if (renderer == RendererKind.Managed) scene.Begin();
            else
            {
                rig.RecordRefused(FailNextDescriptorAllocation, _ => stage(frame));
                Assert.Equal(3, PairedResolveState.Recorded(scene)!.Value.frame_index);
                Assert.Equal(3, scene.LastTemporalDiagnostics.FrameIndex);
            }
            for (; frame < 6; frame++) rig.Record(_ => stage(frame));
            Assert.True(scene.LastTemporalDiagnostics.HistoryValid);
            var pixels = rig.Pixels();
            rig.Close();
            return pixels;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("outline")]
    [InlineData("fine scene format")]
    [InlineData("outlined resolve")]
    [InlineData("scene format")]
    [InlineData("distortion")]
    [InlineData("distortion quality")]
    [InlineData("later view")]
    [InlineData("fine later view")]
    public void ResolveSetsLeaveWithTheImagesTheyName(string change)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        bool fine = change.StartsWith("fine", StringComparison.Ordinal), format = change.EndsWith("scene format", StringComparison.Ordinal);
        bool outline = change == "outline", quality = change == "distortion quality", later = change.EndsWith("later view", StringComparison.Ordinal);
        // Only an upscaled Fine frame stores depth and visibility through a set of its own.
        NativeRendererResolveTests.Resolving(scene, fine && later ? TemporalUpscale.Performance : TemporalUpscale.Native, fine);
        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        scene.Post.Hdr.Enabled = false;
        // With the sharpening this makes two filters, so every frame already uses both display images.
        scene.Post.Quantize = true;
        // The motion view keeps the scene targets of a frame that stops resolving.
        scene.DebugView = SceneDebugView.MotionVectors;
        scene.Post.Outline = !outline;
        var stage = NativeRendererResolveTests.Stage(scene);
        int frame = 0;

        // The odd stretch restarts the next one on the other history slot, where an old set could survive.
        // One frame leaves the second slot on the set of the replaced field or scene targets.
        var before = Settle(changed: false, frames: 4);
        if (later)
        {
            rig.View = 40;
            Assert.False(rig.TryRecordView(FailNextImageCreation));
            rig.View = 48;
            Assert.Equal(before, Settle(changed: false, frames: 2));
            rig.View = 40;
            rig.RecordView();
            Assert.Equal(before.Images, rig.Live().Images);
            rig.Close();
            return;
        }
        var during = Settle(changed: true, frames: quality ? 1 : 5);
        var after = Settle(changed: false, frames: fine ? 1 : 4);
        Assert.Equal(before.Images, after.Images);
        if (quality) Assert.Equal(before.Images, during.Images);
        if (change == "outline") Assert.Equal(before.DescriptorSets, after.DescriptorSets);
        rig.Close();

        Rig.LiveObjects Settle(bool changed, int frames)
        {
            if (outline) scene.Post.Outline = changed;
            if (format) scene.Post.Hdr.Enabled = changed;
            if (change == "outlined resolve")
                scene.Post.Quality.AntiAliasing = changed ? AntiAliasing.Temporal : AntiAliasing.Off;
            for (int end = frame + frames; frame < end; frame++)
                rig.Record(_ =>
                {
                    stage(frame);
                    if (quality) Lens(changed ? DistortionQuality.Reduced : DistortionQuality.Full)(scene);
                    if (later || (change == "distortion" && changed)) Lens(DistortionQuality.Full)(scene);
                });
            return rig.Live();
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(TemporalUpscale.Native)]
    [InlineData(TemporalUpscale.Performance)]
    public void AFourAttachmentDeviceResolvesLikeManaged(TemporalUpscale preset)
    {
        Assert.Equal(Resolve(RendererKind.Managed), Resolve(RendererKind.Native));

        byte[] Resolve(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer(LimitColorAttachments);
            Assert.Equal(4, gpu.GpuDevice.Capabilities.MaxColorAttachments);
            using var rig = new Rig(gpu, 48, renderer, new() { ShadowMapResolution = 256, ShadowCascadeCount = 1 });
            var scene = rig.Scene;
            NativeRendererResolveTests.Resolving(scene, preset);
            scene.TemporalResolveEntryForTests = TemporalResolveEntry.Split;
            // Shadows would withhold the certificate if this device had the visibility attachment.
            scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            var stage = NativeRendererResolveTests.Stage(scene);
            for (int frame = 0; frame < 4; frame++)
            {
                rig.Record(_ => stage(frame));
                if (renderer == RendererKind.Managed) continue;
                var state = PairedResolveState.Recorded(scene)!.Value;
                uint follows = frame == 0 ? 0u : 1u;
                Assert.Equal((uint)khaoz_render_temporal_entry.KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED, state.entry);
                Assert.Equal((1u, follows, follows), (state.visibility_fully_lit, state.visibility_ready, state.certified));
            }
            var pixels = rig.Pixels();
            rig.Close();
            return pixels;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(32)]
    public void FailedFirstCaptureReleasesItsSnapshot(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var other = NativeRendererParityTests.OpenCandidate();
        using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(extent));
        using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
        using var rig = new Rig(gpu, extent);
        var scene = rig.Scene;
        scene.Post.BackgroundColor = Orange;
        rig.Record();

        scene.Post.BackgroundColor = Blue;
        scene.ScreenTransition = new CameraDissolve();
        scene.ScreenTransition.Begin();
        rig.Control(ObserveSetupTexture);
        rig.RecordRefused(host: foreignTarget);

        scene.ClearScreenTransition();
        rig.Record();
        Assert.False(rig.ObservedSetupTextureIsLive());
        rig.Close();
    }

    [NativeRendererFaultTheory]
    [InlineData(40, 40, FailNextDescriptorAllocation)]
    [InlineData(40, 32, FailNextDescriptorAllocation)]
    [InlineData(40, 40, FailNextImageCreation)]
    [InlineData(40, 32, FailNextImageCreation)]
    public void RefusedResizeFallsBackOnBothRenderers(int resized, int retried, byte fault)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var native = Fallback(RendererKind.Native);
        Assert.Equal(Black, native[..4]);
        Assert.Equal(native, Fallback(RendererKind.Managed));

        byte[] Fallback(RendererKind renderer)
        {
            const int extent = 32;
            using var rig = new Rig(gpu, extent, renderer);
            var scene = rig.Scene;
            var post = scene.Post;
            post.RenderScale = RenderScale.FixedInternal;
            post.RenderWidth = post.RenderHeight = extent;
            post.MipFilterFixedInternalDownscale = false;
            post.BackgroundColor = Orange;
            rig.Record();
            var origin = rig.Pixels();

            post.BackgroundColor = Blue;
            scene.ScreenTransition = new CameraDissolve();
            scene.ScreenTransition.Begin();
            rig.Record();
            Assert.Equal(origin, rig.Pixels());

            post.RenderWidth = post.RenderHeight = resized;
            rig.RecordRefused(fault);
            post.RenderWidth = post.RenderHeight = retried;
            rig.Record();
            var pixels = rig.Pixels();
            rig.Close();
            return pixels;
        }
    }

    static Action<Scene3D> Decals(int count) => scene =>
    {
        for (int i = 0; i < count; i++)
            scene.DrawGroundDecal(new GroundDecal
            {
                Center = scene.Camera.Target, Size = new(1f, 0f, 0f, 0f), FillColor = Color.White, FillFraction = 1f,
                EdgeThickness = .05f, VoidFallback = true,
            });
    };

    static Action<Scene3D> Lens(DistortionQuality quality) => scene =>
    {
        scene.DistortionQuality = quality;
        scene.DrawDistortion(new DistortionSprite { Size = 1f, Strength = .6f, Shape = DistortionShape.Lens });
    };

    sealed unsafe class Rig : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SetupLifetime
        {
            public byte ClearRecorded, UploadRecorded, Submitted, Live;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct LiveObjects(uint Images, uint DescriptorSets);

        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct Creations(uint Images, uint Buffers, uint DescriptorSets, uint Pipelines);

        readonly CppGpuDevice _device;
        readonly IGpuTexture _texture;
        readonly IGpuFramebuffer _target;
        readonly nint _fixture;
        readonly int _extent;

        internal Rig(GpuDeviceContext gpu, int extent, RendererKind renderer = RendererKind.Native,
            ShadowSettings? shadows = null)
        {
            _device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
            Assert.True(_device.ValidationState.Armed);
            _extent = View = extent;
            Renderer = renderer;
            _texture = _device.Factory.CreateTexture(HostTexture(extent));
            _target = _device.Factory.CreateFramebuffer(null, _texture);
            Scene = new Scene3D(_device, _target.Outputs, shadows, renderer: renderer);
            Scene.Post.UseSmoothPreset();
            Scene.Post.RenderScale = RenderScale.MatchViewport;
            Scene.Post.Background = BackgroundMode.Solid;
            Scene.Post.Hdr.Enabled = false;
            Scene.Post.Bloom.Enabled = false;
            Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            _fixture = LoadFixture();
        }

        internal Scene3D Scene { get; }

        internal RendererKind Renderer { get; }

        /// <summary>Buffer counts and armed failures then start from a known upload pool.</summary>
        internal bool ResetsUploadPool { get; set; }

        internal void ResetUploadBlocks()
        {
            if (ResetsUploadPool) UploadBlocks.Reset(_device);
        }

        /// <summary>The size views are drawn at, inside a target that keeps the size the rig was made with.</summary>
        internal int View { get; set; }

        internal static GpuTextureDescription HostTexture(int extent) => GpuTextureDescription.Texture2D(
            (uint)extent, (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);

        internal void Control(byte command) => Control(_fixture, command);

        static void Control(nint fixture, byte command) =>
            ((delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control"))(command);

        static nint LoadFixture() => NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);

        internal static GpuDeviceContext OpenArmed(byte command)
        {
            nint fixture = LoadFixture();
            try
            {
                Control(fixture, command);
                return NativeRendererParityTests.OpenCandidate();
            }
            finally { NativeLibrary.Free(fixture); }
        }

        internal LiveObjects Live()
        {
            _device.WaitForIdle();
            LiveObjects live = default;
            ((delegate* unmanaged[Cdecl]<LiveObjects*, void>)NativeLibrary.GetExport(_fixture,
                "gpu_fixture_count_live_objects"))(&live);
            return live;
        }

        /// <summary>How many creations a delayed failure would have counted while <paramref name="draw"/> ran.</summary>
        internal int Created(byte fault, Action draw)
        {
            var made = Created(draw);
            return checked((int)(fault switch
            {
                DelayImageFailure => made.Images, DelayBufferFailure => made.Buffers,
                DelayDescriptorFailure => made.DescriptorSets, DelayPipelineFailure => made.Pipelines, _ => throw new ArgumentOutOfRangeException(nameof(fault)),
            }));
        }

        internal Creations Created(Action draw)
        {
            ResetUploadBlocks();
            var before = Requests();
            draw();
            var after = Requests();
            return new(after.Images - before.Images, after.Buffers - before.Buffers,
                after.DescriptorSets - before.DescriptorSets, after.Pipelines - before.Pipelines);

            Creations Requests()
            {
                Creations made = default;
                ((delegate* unmanaged[Cdecl]<Creations*, void>)NativeLibrary.GetExport(_fixture,
                    "gpu_fixture_count_creations"))(&made);
                return made;
            }
        }

        internal uint LiveBuffers()
        {
            ResetUploadBlocks();
            _device.WaitForIdle();
            return ((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_live_buffers"))();
        }

        /// <summary>The command lists the queue took so far, those of uploads included, and how often the device was drained for them.</summary>
        internal (uint Submissions, long Drains) QueueWork() =>
            (((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_submissions"))(), _device.Counters.DrainCount);

        internal bool ObservedSetupTextureIsLive()
        {
            _device.WaitForIdle();
            SetupLifetime state = default;
            ((delegate* unmanaged[Cdecl]<SetupLifetime*, void>)NativeLibrary.GetExport(_fixture,
                "gpu_fixture_setup_texture_state"))(&state);
            Assert.NotEqual(0, state.ClearRecorded);
            return state.Live != 0;
        }

        internal byte[] Pixels() => GpuReadback.ToRgba(_device, _texture, _extent, _extent);

        internal void Record(Action<Scene3D>? draw = null, byte? fault = null)
        {
            Scene.Begin();
            draw?.Invoke(Scene);
            RecordView(fault);
        }

        // A second call without a new Begin records a later view of the frame.
        internal void RecordView(byte? fault = null, int creation = 1)
        {
            Scene.PrepareFrame(View, View);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(NativeScreenEffectsFaultTests)))
            {
                if (fault is { } armed)
                    for (int i = 0; i < creation; i++) Control(armed);
                Scene.RenderInternal(commands, View, View, _target);
            }
            _device.Submit(commands);
        }

        internal void RecordRefused(byte? fault = null, Action<Scene3D>? draw = null, IGpuFramebuffer? host = null)
        {
            Scene.Begin();
            draw?.Invoke(Scene);
            if (Renderer == RendererKind.Managed)
            {
                Control(fault!.Value);
                var refused = Assert.Throws<VulkanResultException>(() => Scene.PrepareFrame(_extent, _extent));
                Assert.Equal(VulkanResultRefusal.NativeCallFailed, refused.Reason);
                return;
            }
            Assert.False(TryRecordView(fault, host: host));
        }

        /// <summary>Records a native view, or proves that the device refused it.</summary>
        internal bool TryRecordView(byte? fault, int creation = 1, IGpuFramebuffer? host = null, bool submitRefused = false)
        {
            Scene.PrepareFrame(View, View);
            if (fault is not null) ResetUploadBlocks();
            using var commands = _device.Factory.CreateCommandList();
            bool recorded;
            using (GpuRecording.Open(_device, commands, nameof(NativeScreenEffectsFaultTests)))
            {
                if (fault is { } armed)
                    for (int i = 0; i < creation; i++) Control(armed);
                recorded = Scene.TryRecordNativeFrame(commands, View, View, host ?? _target, out var failure);
                if (!recorded) Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
            }
            if (recorded || submitRefused) _device.Submit(commands);
            return recorded;
        }

        internal void RefuseLaterView(RendererKind renderer) =>
            RefusedNativeView.Refuse(_device, Scene, renderer, _extent, _extent);

        internal void Close()
        {
            _device.WaitForIdle();
            uint errors = _device.ValidationState.Errors;
            Assert.True(errors == 0, $"{errors} validation error(s). Recent lines of this process:{Environment.NewLine}"
                + string.Join(Environment.NewLine, GpuValidationConsoleLogging.Recent.Snapshot()));
        }

        public void Dispose()
        {
            Scene.Dispose();
            _target.Dispose();
            _texture.Dispose();
            NativeLibrary.Free(_fixture);
        }
    }
}
