using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.Versioning;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A small game of two seconds with a moving scene, a preview, a HUD, a resize and three captured frames.</summary>
[SupportedOSPlatform("macos")]
internal sealed class WindowSceneGame : GameApp3D, IFrameCaptureTap
{
    const int LoadingFrames = 600;
    internal const int Frames = 120, OverlayFrames = 20, TapFrame = 30, ResizeFrame = 60;
    internal const int Width = 480, Height = 320, ResizedWidth = 600, ResizedHeight = 400;

    static readonly Dictionary<int, string> Named = new() { [50] = "moving", [75] = "resized", [115] = "last" };

    readonly Action<int> _draw;
    readonly Render3DPreview _preview;
    readonly MeshHandle _previewBox;
    readonly SpriteFont _font;
    readonly Texture2D _white;
    readonly List<(string Name, ulong Digest, IGpuTexture Pixels)> _reads = [];
    readonly RendererKind _renderer;
    int _frame = -1, _loading;

    internal WindowSceneGame(MetalWindowFrameFixture fixture, string host, RendererKind renderer)
        : base(Options(fixture, host, renderer), WindowSceneRun.Shadows())
    {
        _renderer = renderer;
        if (renderer == RendererKind.Managed) Scene.EnableManagedFrameDigestCapture();
        _draw = WindowSceneRun.Setup(Scene);
        _preview = MetalCandidateWindowFrameGpuTests.OpenPreview(Window, renderer);
        _previewBox = _preview.Scene.LoadMesh(MeshPrimitives.Box(1.6f));
        _font = Surface2D.LoadDefaultFont(24);
        _white = Surface2D.CreateTexture([255, 255, 255, 255], 1, 1);
    }

    /// <summary>The captured frames by name.</summary>
    internal Dictionary<string, WindowPixels> Captured { get; } = [];

    /// <summary>Frames that the scene drew with the renderer the options chose.</summary>
    internal int DrawnFrames { get; private set; }

    internal CppMetalDevice Device => (CppMetalDevice)Window.GpuDevice;

    static GameAppOptions Options(MetalWindowFrameFixture fixture, string host, RendererKind renderer)
    {
        var options = GameAppOptions.For("Native scene", Width, Height);
        options.Renderer = renderer;
        options.RendererInitializesSwapchain = true;
        options.ClearColor = WindowSceneRun.Survivor;
        // Another app can keep the focus, and a throttled window would take ten times as long.
        options.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        options.FrameCapHz = 60;
        options.DiagnosticsVisibleAtBoot = true;
        options.SuppressCrashReportFile = true;
        options.GraphicsBackendPreference = GpuBackendKind.MetalNative;
        GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
        if (host == WindowSceneHost.Layer)
            options.WindowFactory = _ => WindowSceneHost.Open(fixture, host, Width, Height);
        return options;
    }

    protected override void OnUpdate(float dt)
    {
        // The system shows a window some frames late, and the scene counts its own frames from the first drawable.
        if (_frame < 0 && Device.ReadPresentation().acquisitions == 0)
        {
            if (++_loading == LoadingFrames)
                throw new InvalidOperationException("The window got no drawable. Is it covered or the display asleep?");
            if (_loading % 60 == 0) Window.RequestForeground();
            return;
        }
        _frame++;
        // Its frame rate differs from run to run, so it is gone before the first capture.
        if (_frame == OverlayFrames) Diagnostics!.Overlay.Visible = false;
        if (_frame == TapFrame) Window.AddCaptureTap(this);
        if (_frame == ResizeFrame) Window.Resize(ResizedWidth, ResizedHeight);
        if (_frame == Frames - 1) Quit();
        _preview.Capture(scene => scene.Draw(_previewBox, Matrix4x4.CreateRotationY(_frame * .05f), new Color(.9f, .6f, .1f)));
    }

    // Back and forth, so the scene stays in view.
    protected override void OnDraw3D(Scene3D scene) => _draw(Math.Abs(_frame % 44 - 22));

    protected override void OnPrepareWorld(Frame frame)
    {
        if (_frame >= 0) base.OnPrepareWorld(frame);
    }

    protected override void OnRenderWorld(Frame frame)
    {
        if (_frame < 0)
        {
            frame.Commands.SetFramebuffer(Device.SwapchainFramebuffer!);
            frame.Commands.ClearColorTarget(0, Color.Black);
            return;
        }
        base.OnRenderWorld(frame);
        if (Scene.LastFrameRenderer == _renderer && _preview.Scene.LastFrameRenderer == _renderer) DrawnFrames++;
    }

    protected override void OnDraw2D(SpriteBatch batch)
    {
        if (_frame < 0) return;
        batch.SetScissor(new Rect(16, 16, 96, 24));
        batch.Draw(_white, new Rect(0, 0, Width, Height), new Color(0, 1, 0));
        batch.ClearScissor();
        batch.Draw(_preview.Texture, new Rect(Width - 112, 16, 96, 96), Color.White);
    }

    protected override void OnDrawUi(SpriteBatch batch) =>
        batch.DrawString(_font, "Frame " + _frame, new Vector2(16, 48), Color.White);

    public void Record(FrameCaptureContext context)
    {
        if (!Named.TryGetValue(_frame, out string? name)) return;
        var image = context.AcquireSwapchainImage()
            ?? throw new InvalidOperationException($"Frame {_frame} had no drawable. Is the window covered or the display asleep?");
        var staging = context.Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            image.Width, image.Height, image.Format, GpuTextureUsage.Staging));
        context.Commands.CopyTexture(image, staging);
        _reads.Add((name, (_renderer == RendererKind.Native
            ? Scene.LastNativePacketDigest : Scene.LastManagedPacketDigest)!.Value, staging));
    }

    public void AfterSubmit(FrameCaptureContext context)
    {
        if (_reads.Count == 0) return;
        context.Device.WaitForIdle();
        foreach (var (name, digest, staging) in _reads)
        {
            var map = context.Device.Map(staging, GpuMapMode.Read);
            try
            {
                Captured.Add(name, new(digest, (int)staging.Width, (int)staging.Height,
                    WindowPixels.Unpack(in map, staging.Width, staging.Height, map.RowPitch, staging.Format)));
            }
            finally { context.Device.Unmap(staging); }
            staging.Dispose();
        }
        _reads.Clear();
    }

    public void Detach(Action<IDisposable> retire)
    {
        foreach (var (_, _, staging) in _reads) retire(staging);
        _reads.Clear();
    }

    protected override void OnDispose()
    {
        _preview.Dispose();
        _white.Dispose();
        _font.Dispose();
        base.OnDispose();
    }
}
