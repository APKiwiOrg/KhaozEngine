using System;
using System.Linq;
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

        internal View(IGpuDevice device, TemporalProgramResolver? programs = null,
            TemporalDetailStores stores = TemporalDetailStores.Folded)
        {
            Frame = new TemporalFixture(Width, Height, s => Stage.Setup(s, AntiAliasing.Temporal), device);
            Stores = stores;
            Recorder = Frame.RecordSteps();
            Frame.Scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Fine;
            _shadows = Frame.Scene.Post.Quality.Shadows.Mode;
            _light = Frame.Scene.Post.LightDirection;
            _ambient = Frame.Scene.Post.AmbientColor;
            if (programs is not null) TemporalTestResolve.Install(Frame, programs, stores);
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
    readonly Lazy<View> _shipped, _frozen, _translated;

    public TemporalDetailExactCostFixture()
    {
        _shipped = new(() => new View(Submitted.Record(Device, recordSets: false)));
        _frozen = new(() =>
        {
            var precision = TemporalResolvePrecisionPolicy.For(Device);
            var inputs = Enum.GetValues<TemporalDetailFrozenPrograms.Role>()
                .Select(role => TemporalFrozenOraclePrograms.Detail(role, precision));
            var original = new TemporalFrozenOracleDraws().UseOn(Device, inputs, original: true);
            return new View(original, TemporalDetailFrozenPrograms.Resolve(precision), TemporalDetailStores.SeparateForTests);
        });
        _translated = new(() =>
        {
            var precision = TemporalResolvePrecisionPolicy.For(Device);
            return new View(Submitted.Record(Device, recordSets: false), TemporalDetailFrozenPrograms.Resolve(precision),
                TemporalDetailStores.SeparateForTests);
        });
    }

    internal IGpuDevice Device
    {
        get
        {
            IGpuDevice device = _gpu.Value.GpuDevice;
            MetalSuiteObservation.ObserveDeviceUse(device);
            return device;
        }
    }
    internal View Shipped => _shipped.Value;
    internal View Frozen => _frozen.Value;
    internal View Translated => _translated.Value;
    internal TemporalSubmittedPrograms Submitted { get; } = new();

    /// <summary>Start a row on both views at one frame index and jitter phase, with no history.</summary>
    internal void Reset(TemporalUpscale preset, bool shadowed, bool qualify = false)
    {
        _ = Device;
        View[] views = qualify ? [Shipped, Frozen, Translated] : [Shipped, Frozen];
        long latest = views.Max(view => view.Frame.Scene.CurrentFrameView.FrameIndex);
        int phases = TemporalJitter.PhaseCount(TemporalSettings.DisplayOverInternal(preset));
        long first = latest + 2;
        int skip = (int)((phases - first % phases) % phases);
        foreach (View view in views)
        {
            view.Frame.SkipFrames(checked((int)(latest - view.Frame.Scene.CurrentFrameView.FrameIndex)) + skip);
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
        if (_translated.IsValueCreated) _translated.Value.Dispose();
        if (_frozen.IsValueCreated) _frozen.Value.Dispose();
        if (_shipped.IsValueCreated) _shipped.Value.Dispose();
        if (_gpu.IsValueCreated) _gpu.Value.Dispose();
    }
}
