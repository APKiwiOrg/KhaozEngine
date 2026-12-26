using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Render3D;

public sealed class TransitionResizeRefusalTests
{
    const int W = 64, H = 32, Resized = 72;

    public enum Allocation { Texture, Framebuffer }

    [Theory]
    [InlineData(Allocation.Texture, Resized)]
    [InlineData(Allocation.Texture, W)]
    [InlineData(Allocation.Framebuffer, Resized)]
    [InlineData(Allocation.Framebuffer, W)]
    public void EveryRefusedResizeAllocationEndsTheSnapshotAndIsRebuilt(Allocation kind, int retried)
    {
        int allocations = AllocationsInAResizingPrepare(kind);
        Assert.NotEqual(0, allocations);
        for (int refused = 0; refused < allocations; refused++)
        {
            using var frames = new Frames();
            frames.CaptureOrigin();
            frames.Scene.Post.RenderWidth = Resized;
            frames.Scene.Begin();
            frames.Refuse(kind, refused);
            Assert.ThrowsAny<Exception>(() => frames.Scene.PrepareFrame(W, H));
            frames.Allow();

            frames.Scene.Post.RenderWidth = retried;
            frames.Record();
            Assert.False(frames.BoundAMissingTarget(), $"refused allocation {refused}");
            Assert.True(frames.Uploaded(KHAOZ_RENDER_IMAGE_TRANSITION_SOLID), $"refused allocation {refused}");
            Assert.False(frames.Uploaded(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE), $"refused allocation {refused}");
        }
    }

    static int AllocationsInAResizingPrepare(Allocation kind)
    {
        using var frames = new Frames();
        frames.CaptureOrigin();
        frames.Scene.Post.RenderWidth = Resized;
        frames.Scene.Begin();
        int before = frames.Created(kind);
        frames.Scene.PrepareFrame(W, H);
        return frames.Created(kind) - before;
    }

    sealed class Frames : IDisposable
    {
        readonly FakeGpuDevice _device = new();
        readonly IGpuTexture _host;
        readonly IGpuFramebuffer _target;
        readonly IGpuCommandList _commands;
        readonly RecordingGpuCommandList _trace;

        internal Frames()
        {
            _host = _device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                W, H, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            _target = _device.Factory.CreateFramebuffer(null, _host);
            Scene = new Scene3D(_device, _target.Outputs, renderer: RendererKind.Managed);
            Scene.Post.RenderScale = RenderScale.FixedInternal;
            Scene.Post.RenderWidth = W;
            Scene.Post.RenderHeight = H;
            _commands = _device.Factory.CreateCommandList();
            _trace = new RecordingGpuCommandList(_commands);
        }

        internal Scene3D Scene { get; }

        FakeGpuResourceFactory Factory => (FakeGpuResourceFactory)_device.Factory;

        internal int Created(Allocation kind) =>
            kind == Allocation.Texture ? Factory.Textures.Count : Factory.Framebuffers.Count;

        internal void Refuse(Allocation kind, int successfulCreates)
        {
            if (kind == Allocation.Texture) Factory.FailTextureCreationAfter(successfulCreates);
            else Factory.ThrowOnFramebufferCreate = Factory.Framebuffers.Count + successfulCreates + 1;
        }

        internal void Allow() => Factory.ThrowOnTextureCreate = Factory.ThrowOnFramebufferCreate = 0;

        internal void CaptureOrigin()
        {
            Record();
            Scene.ScreenTransition = new CameraDissolve();
            Scene.ScreenTransition.Begin();
            Record();
            Assert.True(Uploaded(KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE));
        }

        internal void Record()
        {
            Scene.Begin();
            Scene.PrepareFrame(W, H);
            _trace.Clear();
            using (GpuRecording.Open(_device, _commands, nameof(TransitionResizeRefusalTests)))
                Scene.RenderInternal(_trace, W, H, _target);
            _device.Submit(_commands);
        }

        internal bool BoundAMissingTarget() => _trace.FramebufferBindings.Contains(null!);

        internal bool Uploaded(KhaozEngine.Native.Interop.khaoz_render_image_kind kind)
        {
            var buffer = Scene.ManagedFrameUploadBuffer(kind);
            foreach (var upload in _trace.Uploads)
                if (ReferenceEquals(upload.Buffer, buffer)) return true;
            return false;
        }

        public void Dispose()
        {
            _trace.Dispose();
            Scene.Dispose();
            _target.Dispose();
            _host.Dispose();
            _device.Dispose();
        }
    }
}
