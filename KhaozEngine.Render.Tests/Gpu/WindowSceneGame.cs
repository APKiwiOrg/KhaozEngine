using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gpu;

internal readonly record struct WindowSceneFrame(int Index, RendererKind? Renderer, RendererKind? PreviewRenderer,
    ulong? Digest, uint Width, uint Height);

/// <summary>A small game with a moving scene, a preview, a HUD, a resize and captures.</summary>
internal class WindowSceneGame : GameApp3D, IFrameCaptureTap
{
    const int LoadingFrames = 600;
    internal const int Frames = 120, OverlayFrames = 20, TapFrame = 30, ResizeFrame = 60;
    internal const int Width = 480, Height = 320, ResizedWidth = 600, ResizedHeight = 400;

    readonly Func<IGpuDevice, bool> _windowReady;
    readonly Func<int, string?> _captureName;

    readonly Action<int> _draw;
    readonly Render3DPreview _preview;
    readonly MeshHandle _previewBox;
    readonly SpriteFont _font;
    readonly Texture2D _white;
    readonly List<(string Name, ulong Digest, IGpuTexture Pixels)> _reads = [];
    readonly RendererKind _renderer;
    int _frame = -1, _loading;

    internal WindowSceneGame(GameAppOptions options, RendererKind renderer, Func<IGpuDevice, bool> windowReady,
        Func<int, string?> captureName) : base(options, WindowSceneContent.Shadows())
    {
        (_renderer, _windowReady, _captureName) = (renderer, windowReady, captureName);
        if (renderer == RendererKind.Managed) Scene.EnableManagedFrameDigestCapture();
        _draw = WindowSceneContent.Setup(Scene);
        _preview = WindowSceneContent.OpenPreview(Window, renderer);
        _previewBox = _preview.Scene.LoadMesh(MeshPrimitives.Box(1.6f));
        _font = Surface2D.LoadDefaultFont(24);
        _white = Surface2D.CreateTexture([255, 255, 255, 255], 1, 1);
    }

    /// <summary>The captured frames by name.</summary>
    internal Dictionary<string, WindowPixels> Captured { get; } = [];

    /// <summary>Frames that the scene drew with the renderer the options chose.</summary>
    internal int DrawnFrames { get; private set; }

    internal IGpuDevice Device => Window.GpuDevice;

    protected WindowSceneFrame? RecordedFrame { get; private set; }

    internal static GameAppOptions Options(RendererKind renderer)
    {
        var options = GameAppOptions.For("Native scene", Width, Height);
        options.Renderer = renderer;
        options.RendererInitializesSwapchain = true;
        options.ClearColor = WindowSceneContent.Survivor;
        // Another app can keep the focus, and a throttled window would take ten times as long.
        options.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        options.FrameCapHz = 60;
        options.DiagnosticsVisibleAtBoot = true;
        options.SuppressCrashReportFile = true;
        return options;
    }

    protected override void OnUpdate(float dt)
    {
        // The system shows a window some frames late, and the scene counts its own frames from the first drawable.
        if (_frame < 0 && !_windowReady(Device))
        {
            if (++_loading == LoadingFrames)
                throw new InvalidOperationException("The window supplied no drawable.");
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
        var target = Device.SwapchainFramebuffer!;
        RendererKind? renderer = Scene.LastFrameRenderer, previewRenderer = _preview.Scene.LastFrameRenderer;
        ulong? digest = renderer == RendererKind.Native ? Scene.LastNativePacketDigest : Scene.LastManagedPacketDigest;
        RecordedFrame = new(_frame, renderer, previewRenderer, digest, target.Width, target.Height);
        if (renderer == _renderer && previewRenderer == _renderer) DrawnFrames++;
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
        if (_captureName(_frame) is not { } name) return;
        ulong digest = RecordedFrame?.Digest
            ?? throw new InvalidOperationException($"Frame {_frame} did not supply a scene packet.");
        var image = context.AcquireSwapchainImage()
            ?? throw new InvalidOperationException($"Frame {_frame} had no copyable drawable.");
        var staging = context.Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            image.Width, image.Height, image.Format, GpuTextureUsage.Staging));
        _reads.Add((name, digest, staging));
        context.Commands.CopyTexture(image, staging);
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
                    WindowPixels.Unpack(in map, staging.Width, staging.Height, map.RowPitch, staging.Format))
                {
                    SourceFormat = staging.Format,
                });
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
