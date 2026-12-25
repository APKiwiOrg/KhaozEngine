using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One renderer's scene and a 2D pass in an open window, in frames recorded the way a host with its own surfaces does.</summary>
[SupportedOSPlatform("macos")]
internal sealed class WindowSceneRun : IDisposable
{
    internal static readonly Color Survivor = new(1, 0, 1);

    readonly MetalWindowFrameFixture _fixture;
    readonly AppWindow _window;
    readonly CppMetalDevice _device;
    readonly RendererKind _renderer;
    readonly bool _drawables;
    readonly Frame _frame = new();
    readonly IGpuCommandList _commands;
    readonly Render2DSurface _canvas;
    readonly Action<int> _draw;
    readonly List<(ulong Digest, IGpuBuffer Pixels, uint Width, uint Height)> _reads = [];

    internal WindowSceneRun(MetalWindowFrameFixture fixture, AppWindow window, RendererKind renderer, string host)
    {
        (_fixture, _window, _renderer) = (fixture, window, renderer);
        // A hidden window has no drawable, so its frames go into the device's own texture.
        _drawables = host == WindowSceneHost.Layer;
        _device = Assert.IsAssignableFrom<CppMetalDevice>(window.GpuDevice);
        _commands = _device.Factory.CreateCommandList();
        _canvas = new Render2DSurface(window);
        White = _canvas.CreateTexture([255, 255, 255, 255], 1, 1);
        Surface = new Render3DSurface(window, Shadows(), renderer);
        if (renderer == RendererKind.Managed) Surface.Scene.EnableManagedFrameDigestCapture();
        _draw = Setup(Surface.Scene);
    }

    internal Render3DSurface Surface { get; }
    internal Texture2D White { get; }

    /// <summary>The drawable textures the captured frames were drawn into, which only the fixture's layer reports.</summary>
    internal HashSet<nuint> Drawables { get; } = [];

    internal static ShadowSettings Shadows() => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2, ShadowMaxDistance = 40f,
    };

    /// <summary>A lit scene with a moving caster, resolved over its earlier frames.</summary>
    internal static Action<int> Setup(Scene3D scene)
    {
        NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Native);
        scene.Post.Bloom.Enabled = true;
        scene.Post.Bloom.Threshold = .5f;
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        // From the side, where the camera sees the shadows.
        scene.Post.LightDirection = new(.6f, -.5f, -.3f);
        return NativeRendererResolveTests.Stage(scene);
    }

    /// <summary>Runs one frame through the window's own phases. A suppressed one is prepared and never recorded.</summary>
    internal void Draw(int index, Action<SpriteBatch, Frame>? hud = null, Action<int>? beforeScene = null,
        Action<int>? insideScene = null, Action<IGpuCommandList>? beforeRecord = null, bool suppressed = false,
        bool hostClears = true) => Run(frame =>
        {
            beforeScene?.Invoke(index);
            Surface.Scene.BeginFrame(frame.Submission);
            insideScene?.Invoke(index);
            _draw(index);
            Surface.Scene.PrepareFrame(frame.Width, frame.Height);
        }, frame =>
        {
            if (frame.RenderSuppressed) return;
            beforeRecord?.Invoke(frame.Commands);
            Surface.Render(frame);
            Assert.Equal(_renderer, Surface.Scene.LastFrameRenderer);
            Assert.True(Surface.Scene.LastShadowPassDiagnostics.RigidDrawCalls > 0);
            if (hud is not null)
            {
                _canvas.NewFrame(frame);
                _canvas.Batch.Begin();
                hud(_canvas.Batch, frame);
                _canvas.Batch.End();
            }
            Capture(frame.Commands, (_renderer == RendererKind.Native
                ? Surface.Scene.LastNativePacketDigest : Surface.Scene.LastManagedPacketDigest)!.Value);
        }, suppressed, hostClears);

    /// <summary>Runs one frame the way a game does while it is minimised, without a prepare or a record.</summary>
    internal void Skip() => Run(null, _ => { }, suppressed: true, hostClears: true);

    /// <summary>Fills one drawable with a colour the scene never draws.</summary>
    internal void Fill() => Run(null, frame =>
    {
        frame.Commands.SetFramebuffer(_device.SwapchainFramebuffer!);
        frame.Commands.ClearColorTarget(0, Survivor);
    }, suppressed: false, hostClears: false);

    void Run(Action<Frame>? prepare, Action<Frame> record, bool suppressed, bool hostClears)
    {
        _frame.Commands = _commands;
        _frame.RenderSuppressed = suppressed;
        _frame.SetMetrics(_window.FramebufferWidth, _window.FramebufferHeight, _window.WindowWidth,
            _window.WindowHeight, 0f);
        FramePhases.Run(_frame, !suppressed, _device, _commands, Survivor, prepare, record, null, 0,
            rendererInitializesSwapchain: !hostClears);
    }

    void Capture(IGpuCommandList commands, ulong digest)
    {
        var target = _device.SwapchainFramebuffer!;
        var pixels = _device.Factory.CreateBuffer(new(Pitch(target.Width) * target.Height, GpuBufferUsage.Staging));
        _reads.Add((digest, pixels, target.Width, target.Height));
        _fixture.CopyDrawable(_device, commands, pixels);
        Assert.Equal(_drawables, (_device.ReadPresentation().flags
            & (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        if (_drawables) Drawables.Add(_fixture.AcquiredDrawableTexture());
    }

    internal IReadOnlyList<WindowPixels> Read()
    {
        _device.WaitForIdle();
        return _reads.Select(read =>
        {
            var map = _device.Map(read.Pixels, GpuMapMode.Read);
            try
            {
                return new WindowPixels(read.Digest, (int)read.Width, (int)read.Height,
                    WindowPixels.Unpack(in map, read.Width, read.Height, Pitch(read.Width), GpuPixelFormat.B8G8R8A8UNorm));
            }
            finally { _device.Unmap(read.Pixels); }
        }).ToList();
    }

    static uint Pitch(uint width) => (width * 4 + 255) & ~255u;

    /// <summary>Closes the window with the scene still alive, in the order GameApp3D closes it.</summary>
    internal void CloseWindow()
    {
        _window.ValidateDisposal();
        Assert.Null(_window.PrepareForDisposal());
        Dispose();
        _window.Dispose();
        Assert.True(_window.IsDisposed);
    }

    /// <summary>Disposes a surface and checks that its native renderer is gone, which outlives a scene that forgets it unnoticed.</summary>
    internal static void Close(Render3DSurface surface, RendererKind renderer)
    {
        surface.Dispose();
        if (renderer == RendererKind.Native)
            Assert.Throws<ObjectDisposedException>(() => surface.Scene.CopyNativePackedImage(
                khaoz_render_image_kind.KHAOZ_RENDER_IMAGE_RIGID_INSTANCES, []));
    }

    public void Dispose()
    {
        Close(Surface, _renderer);
        foreach (var read in _reads) read.Pixels.Dispose();
        _reads.Clear();
        White.Dispose();
        _canvas.Dispose();
        _commands.Dispose();
        _frame.DisposeSubmission();
    }
}
