using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Prints what a warm frame costs with each renderer on one C++ device and checks no time.</summary>
[Collection("GpuTimingSensitive")]
[Trait("Category", "Diagnostic")]
public sealed class NativeRendererCostDiagnosticTests(ITestOutputHelper output)
{
    const int WarmUp = 60, Frames = 240;

    // In the small target the kernels of the ocean are nearly all of the frame.
    [NativeRendererCandidateTheory]
    [InlineData("scene3d_cascade_wide", 1920, 1080)]
    [InlineData("quality_resolve", 1920, 1080)]
    [InlineData("ocean", 1920, 1080)]
    [InlineData("ocean", 64, 64)]
    public void BothRenderersReportTheirWarmFrameCost(string sceneName, int width, int height)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        using var managed = new CostRun(device, RendererKind.Managed, sceneName, width, height);
        using var native = new CostRun(device, RendererKind.Native, sceneName, width, height);

        for (int frame = 0; frame < WarmUp + Frames; frame++)
        {
            // Alternate the order so clock drift reaches both renderers alike.
            var (first, second) = frame % 2 == 0 ? (managed, native) : (native, managed);
            first.Draw(frame, measured: frame >= WarmUp);
            second.Draw(frame, measured: frame >= WarmUp);
        }
        for (int frame = WarmUp + Frames; frame < WarmUp + 2 * Frames; frame++)
            native.Draw(frame, measured: false, timePacket: true);

        output.WriteLine($"{sceneName} on {device.Capabilities.DeviceName} ({device.Backend}), {width}x{height}, "
            + $"{Frames} frames after {WarmUp}, queue drained after each. Median (10th to 90th percentile) in ms.");
        managed.Report(output);
        native.Report(output);
    }

    sealed class CostRun : IDisposable
    {
        readonly IGpuDevice _device;
        readonly RendererKind _renderer;
        readonly IGpuTexture _texture;
        readonly IGpuFramebuffer _target;
        readonly IGpuCommandList _commands;
        readonly IGpuFence _completion;
        readonly IGpuTimestampPool? _timestamps;
        readonly Scene3D _scene;
        readonly Action<int> _draw;
        readonly string _sceneName;
        readonly int _width, _height;
        readonly List<double> _prepare = [], _record = [], _both = [], _packet = [], _gpu = [];
        int _atlasDraws;
        double _firstWait;

        internal CostRun(IGpuDevice device, RendererKind renderer, string sceneName, int width, int height)
        {
            _device = device;
            _renderer = renderer;
            (_sceneName, _width, _height) = (sceneName, width, height);
            _texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            _target = device.Factory.CreateFramebuffer(null, _texture);
            _commands = device.Factory.CreateCommandList();
            _completion = device.Factory.CreateFence();
            if (device.Capabilities.SupportsTimestamps && _commands is IGpuCommandListTimestampEnd)
                _timestamps = device.Factory.CreateTimestampPool(2);
            _scene = new Scene3D(device, _target.Outputs, renderer: renderer);
            _draw = sceneName switch { "quality_resolve" => QualityResolve(_scene), "ocean" => Ocean(_scene), _ => CascadeWide(_scene) };
        }

        internal void Draw(int frame, bool measured, bool timePacket = false)
        {
            _scene.Begin();
            _draw(frame);
            long start = Stopwatch.GetTimestamp();
            _scene.PrepareFrame(_width, _height);
            double prepare = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (timePacket) _packet.Add(PreparePacketAgain());

            double record;
            _completion.Reset();
            using (GpuRecording.Open(_device, _commands, nameof(NativeRendererCostDiagnosticTests)))
            {
                if (_timestamps is not null)
                {
                    _commands.BeginTimestamps(_timestamps, 2);
                    _commands.WriteTimestamp(_timestamps, 0);
                }
                start = Stopwatch.GetTimestamp();
                _scene.RenderInternal(_commands, _width, _height, _target);
                record = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (_timestamps is not null)
                    ((IGpuCommandListTimestampEnd)_commands).FinishTimestampsOnEnd(_timestamps, 1);
            }
            _device.Submit(_commands, _completion);
            _device.WaitForIdle();

            Span<ulong> ticks = stackalloc ulong[2];
            double period = 0;
            bool timed = _timestamps?.TryResolve(_completion, ticks, out period) == GpuTimestampStatus.Ready;
            RequireDrawnFrame(frame);
            if (frame == 0) _firstWait = _scene.LastWaterStats.OceanStallMs;
            if (!measured) return;
            _prepare.Add(prepare);
            _record.Add(record);
            _both.Add(prepare + record);
            if (timed) _gpu.Add(ticks[1] * period / 1e6);
            if (_scene.LastShadowPassDiagnostics.Rendered) _atlasDraws++;
        }

        void RequireDrawnFrame(int frame)
        {
            Assert.Equal(_renderer, _scene.LastFrameRenderer);
            Assert.True(_scene.LastFrameStats.DrawCalls > 0);
            if (_sceneName == "ocean")
            {
                Assert.Equal(_renderer == RendererKind.Managed && frame == 0 ? 1 : 0, _scene.LastWaterStats.OceanStalls);
            }
            else if (_sceneName == "quality_resolve")
            {
                Assert.Equal(AmbientOcclusionStatus.Active, _scene.EffectiveAmbientOcclusion);
                Assert.Equal(frame > 0, _scene.LastTemporalDiagnostics.HistoryValid);
            }
            else
                Assert.True(_scene.LastShadowPassDiagnostics.Active);
        }

        unsafe double PreparePacketAgain()
        {
            var packet = _scene.LastNativeFramePacket;
            khaoz_render_prepare_results results;
            khaoz_render_refusal refusal;
            fixed (byte* bytes = packet)
            {
                long start = Stopwatch.GetTimestamp();
                int status = KhaozNative.khaoz_render_prepare(_scene.NativeRendererTokenForTests, bytes,
                    (uint)packet.Length, &results, &refusal);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.Equal((int)khaoz_status_code.KHAOZ_OK, status);
                Assert.Equal(_scene.LastNativePacketDigest, results.packet_digest);
                return elapsed;
            }
        }

        internal void Report(ITestOutputHelper output)
        {
            string packet = _packet.Count == 0 ? "" : $", packet call repeated on a prepared frame {Summary(_packet)}";
            string gpu = _gpu.Count == 0 ? "not available" : $"{Summary(_gpu)} over {_gpu.Count} frames";
            output.WriteLine($"  {_renderer}: prepare {Summary(_prepare)}, record {Summary(_record)}, both {Summary(_both)}"
                + $"{packet}, GPU {gpu}, {_scene.LastFrameStats.DrawCalls} scene draws, "
                + $"shadow atlas drawn in {_atlasDraws} frames, waited {_firstWait:0.0000} for the ocean of the first frame.");
        }

        static string Summary(List<double> samples)
        {
            samples.Sort();
            double At(double share) => samples[(int)(share * (samples.Count - 1))];
            return string.Create(CultureInfo.InvariantCulture, $"{At(.5):0.0000} ({At(.1):0.0000} to {At(.9):0.0000})");
        }

        public void Dispose()
        {
            _device.WaitForIdle();
            _scene.Dispose();
            _timestamps?.Dispose();
            _completion.Dispose();
            _commands.Dispose();
            _target.Dispose();
            _texture.Dispose();
        }
    }

    static Action<int> CascadeWide(Scene3D scene)
    {
        Action<Scene3D>? draw = null;
        var fixture = new CascadeShadowGpuTests
        {
            Capture = (_, _, _, setup, drawFrame, _) =>
            {
                setup(scene);
                draw = drawFrame;
                throw new NativeGoldenCapture.Verified();
            },
        };
        Assert.Throws<NativeGoldenCapture.Verified>(fixture.Golden3D_CascadeWide);
        float azimuth = scene.Camera.Azimuth;
        return frame =>
        {
            // A still camera would reuse the atlas and leave the shadow pass out of every warm frame.
            scene.Camera.Azimuth = azimuth + .002f * Swing(frame);
            draw!(scene);
        };
    }

    static Action<int> QualityResolve(Scene3D scene)
    {
        NativeRendererResolveTests.Resolving(scene, TemporalUpscale.Quality, fine: true);
        scene.Post.AmbientOcclusion.Enabled = true;
        scene.Post.Bloom.Enabled = true;
        var draw = NativeRendererResolveTests.Stage(scene);
        return frame => draw(Swing(frame));
    }

    static Action<int> Ocean(Scene3D scene)
    {
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Quality.Shadows.Mode = ShadowMode.Off;
        var water = post.Water;
        (water.WaveSource, water.GridMode) = (WaterWaveSource.FftOcean, WaterGridMode.Clipmap);
        (water.SeaState.CascadeResolution, water.SeaState.CascadeCount) = (256, 3);
        scene.Camera.Frame(Vector3.Zero, new Vector3(46f, 30f, 46f));
        var bed = scene.LoadMesh(MeshPrimitives.Tile(160f, 1f));
        return frame =>
        {
            // Managed predicts these steps exactly, so it waits in its first frame only.
            scene.EffectTimeSeconds = frame / 64f;
            scene.Draw(bed, Matrix4x4.CreateTranslation(0f, -12f, 0f), new Color(.18f, .2f, .18f));
            scene.DrawWater(new WaterPlane(0f, 0f, 0f, 70f));
        };
    }

    static int Swing(int frame) => Math.Abs(frame % 16 - 8);
}
