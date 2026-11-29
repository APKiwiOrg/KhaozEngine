using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One device and two lazy Fine views of the moving field: one shipped, one on the frozen programs and stores.</summary>
public sealed class TemporalDetailExactCostFixture : IDisposable
{
    internal const int Width = 192, Height = 108;
    const float OrthoSize = 4.5f;

    public sealed class View : IDisposable
    {
        internal readonly FrontStage Stage = new(Width, Height, OrthoSize);
        internal readonly TemporalFixture Frame;
        internal readonly TemporalDetailStores Stores;
        internal readonly RecordingGpuCommandList Recorder;
        readonly ShadowMode _shadows;
        readonly Vector3 _light;
        readonly Color _ambient;

        internal View(IGpuDevice device, Func<string, string>? rewrite,
            TemporalDetailStores stores = TemporalDetailStores.Folded)
        {
            Frame = new TemporalFixture(Width, Height, s => Stage.Setup(s, AntiAliasing.Temporal), device);
            Stores = stores;
            Recorder = Frame.RecordSteps();
            Frame.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            _shadows = Frame.Scene.Post.Quality.Shadows.Mode;
            _light = Frame.Scene.Post.LightDirection;
            _ambient = Frame.Scene.Post.AmbientColor;
            if (rewrite is not null) TemporalTestResolve.Install(Frame, rewrite, stores);
        }

        /// <summary>The key shadow the Fine cost capture uses, or the stage's own fully lit setup.</summary>
        internal void Light(bool shadowed)
        {
            var post = Frame.Scene.Post;
            post.Quality.Shadows.Mode = shadowed ? ShadowMode.ShadowMap : _shadows;
            post.LightDirection = shadowed ? Vector3.Normalize(new Vector3(0.4f, -0.6f, -1f)) : _light;
            post.AmbientColor = shadowed ? new Color(0.3f, 0.3f, 0.3f, 1f) : _ambient;
        }

        internal byte[] Draw(Action<Scene3D, int> path, int frame) => Frame.Frame((s, _) => path(s, frame));

        public void Dispose() => Frame.Dispose();
    }

    readonly Lazy<GpuDeviceContext> _gpu = new(() => GpuDeviceContext.CreateHeadless());
    readonly Lazy<View> _shipped, _frozen;

    public TemporalDetailExactCostFixture()
    {
        _shipped = new(() => new View(Device, null));
        _frozen = new(() =>
        {
            Rewrite = new TemporalDetailFrozenRewrite(TemporalResolvePrecisionPolicy.For(Device));
            return new View(Device, Rewrite.Rewrite, TemporalDetailStores.SeparateForTests);
        });
    }

    internal IGpuDevice Device => _gpu.Value.GpuDevice;
    internal View Shipped => _shipped.Value;
    internal View Frozen => _frozen.Value;

    /// <summary>The frozen view's rewrite, null until that view exists.</summary>
    internal TemporalDetailFrozenRewrite? Rewrite { get; private set; }

    /// <summary>Start a row on both views at one frame index and jitter phase, with no history.</summary>
    internal void Reset(TemporalUpscale preset, bool shadowed)
    {
        View shipped = Shipped, frozen = Frozen;
        Rewrite!.BeginRow();
        long delta = shipped.Frame.Scene.CurrentFrameView.FrameIndex - frozen.Frame.Scene.CurrentFrameView.FrameIndex;
        if (delta > 0) frozen.Frame.SkipFrames(checked((int)delta));
        if (delta < 0) shipped.Frame.SkipFrames(checked((int)-delta));
        int phases = TemporalJitter.PhaseCount(TemporalSettings.DisplayOverInternal(preset));
        long first = Math.Max(shipped.Frame.Scene.CurrentFrameView.FrameIndex, frozen.Frame.Scene.CurrentFrameView.FrameIndex) + 2;
        int skip = (int)((phases - first % phases) % phases);
        foreach (View view in new[] { shipped, frozen })
        {
            view.Frame.SkipFrames(skip);
            Scene3D scene = view.Frame.Scene;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Temporal.Upscale = preset;
            view.Light(shadowed);
            view.Draw(TemporalDetailExactCostGpuTests.Path(view.Stage, TemporalDetailExactCostGpuTests.CameraPath.Still), 0);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
        }
    }

    public void Dispose()
    {
        if (_frozen.IsValueCreated) _frozen.Value.Dispose();
        if (_shipped.IsValueCreated) _shipped.Value.Dispose();
        if (_gpu.IsValueCreated) _gpu.Value.Dispose();
    }
}
