using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed partial class NativeScreenEffectsFaultTests
{
    private const byte ObserveSetupTexture = 55;
    private const byte FailNextImageCreation = 75;
    private const byte FailNextBufferCreation = 76;
    private const byte FailNextDescriptorAllocation = 106;
    private const byte FailFourthDescriptorAllocation = 109;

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

        readonly CppGpuDevice _device;
        readonly IGpuTexture _texture;
        readonly IGpuFramebuffer _target;
        readonly nint _fixture;
        readonly int _extent;
        readonly RendererKind _renderer;

        internal Rig(GpuDeviceContext gpu, int extent, RendererKind renderer = RendererKind.Native)
        {
            _device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
            Assert.True(_device.ValidationState.Armed);
            _extent = extent;
            _renderer = renderer;
            _texture = _device.Factory.CreateTexture(HostTexture(extent));
            _target = _device.Factory.CreateFramebuffer(null, _texture);
            Scene = new Scene3D(_device, _target.Outputs, renderer: renderer);
            Scene.Post.UseSmoothPreset();
            Scene.Post.RenderScale = RenderScale.MatchViewport;
            Scene.Post.Background = BackgroundMode.Solid;
            Scene.Post.Hdr.Enabled = false;
            Scene.Post.Bloom.Enabled = false;
            Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            _fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        }

        internal Scene3D Scene { get; }

        internal static GpuTextureDescription HostTexture(int extent) => GpuTextureDescription.Texture2D(
            (uint)extent, (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);

        internal void Control(byte command) =>
            ((delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_control"))(command);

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
            Scene.PrepareFrame(_extent, _extent);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(NativeScreenEffectsFaultTests)))
            {
                if (fault is { } armed) Control(armed);
                Scene.RenderInternal(commands, _extent, _extent, _target);
            }
            _device.Submit(commands);
        }

        internal void RecordRefused(byte? fault = null, Action<Scene3D>? draw = null, IGpuFramebuffer? host = null)
        {
            Scene.Begin();
            draw?.Invoke(Scene);
            if (_renderer == RendererKind.Managed)
            {
                Control(fault!.Value);
                var refused = Assert.Throws<VulkanResultException>(() => Scene.PrepareFrame(_extent, _extent));
                Assert.Equal(VulkanResultRefusal.NativeCallFailed, refused.Reason);
                return;
            }
            Scene.PrepareFrame(_extent, _extent);
            using var commands = _device.Factory.CreateCommandList();
            using (GpuRecording.Open(_device, commands, nameof(NativeScreenEffectsFaultTests)))
            {
                if (fault is { } armed) Control(armed);
                Assert.False(Scene.TryRecordNativeFrame(commands, _extent, _extent, host ?? _target, out var failure));
                Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
            }
        }

        internal void RefuseLaterView(NativeRendererFeature feature) =>
            NativeRendererMotionTests.Refuse(_device, Scene, _extent, _extent, feature);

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
