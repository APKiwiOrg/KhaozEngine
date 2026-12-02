using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Render3D.Internal.FragmentPassResources;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Re-evaluate the production decision over the frame's unchanged resolve inputs, without feedback.</summary>
internal sealed class TemporalMotionClarityProbe : IDisposable
{
    internal sealed record Diagnostics(double Motion, double CurrentWeight, double Released, double Veto,
        double Shimmer, double Clipped, double Disoccluded, double Reactive,
        double Confidence, double Lock, double Drift, double Swing, double StillShare, double FineShare);
    readonly IGpuDevice _device;
    readonly bool _fine;
    readonly IGpuResourceLayout? _detailLayout;
    readonly IGpuTexture _decisions, _flags;
    readonly IGpuFramebuffer _target;
    readonly IGpuCommandList _commands;
    readonly TemporalVisibilityPipelinePair? _programs;
    readonly IGpuShaderSet? _fineShaders;
    readonly IGpuPipeline? _finePipeline;

    internal TemporalMotionClarityProbe(TemporalFixture fx, TemporalDetailGate gate = TemporalDetailGate.Production)
    {
        _device = fx.Device;
        IGpuResourceFactory factory = _device.Factory;
        IGpuTexture Texture() => factory.CreateTexture(GpuTextureDescription.Texture2D(
            TemporalMotionClarityStage.W, TemporalMotionClarityStage.H, GpuPixelFormat.R16G16B16A16Float,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        _decisions = Texture();
        _flags = Texture();
        _target = factory.CreateFramebuffer(null, _decisions, _flags);
        _commands = factory.CreateCommandList();
        TemporalResolveRenderer renderer = fx.Scene.TemporalResolveRendererForTests!;
        _fine = fx.Scene.TemporalHistory.DetailStore is not null;
        if (_fine)
        {
            _detailLayout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
                T("DetailColor"), T("DetailClassification")));
            _fineShaders = factory.CreateShaders(TemporalDetailFixturePrograms.Get("motion-fine",
                TemporalDetailFixturePrograms.GateVariant(gate)));
            _finePipeline = TemporalResolveRenderer.Fullscreen(factory, _fineShaders,
                [renderer.ResolveLayout, _detailLayout], _target.Outputs);
        }
        else
        {
            _programs = new TemporalVisibilityPipelinePair(factory,
                new(TemporalDetailFixturePrograms.Get("motion-display", "checked"), true),
                new(TemporalDetailFixturePrograms.Get("motion-display", "certified"), false),
                [renderer.ResolveLayout], [renderer.FullyLitResolveLayout], _target.Outputs);
        }
    }

    internal Diagnostics Read(TemporalFixture fx)
    {
        TemporalResolveRenderer renderer = fx.Scene.TemporalResolveRendererForTests!;
        using (GpuRecording.Open(_device, _commands, nameof(TemporalMotionClarityProbe)))
        {
            // A new recording can bind another uniform-ring segment. Re-upload this frame's exact values before use.
            var uniforms = renderer.LastUniforms;
            renderer.PrepareUniforms(_commands, uniforms,
                new TemporalDepthStoreUniforms { CurrentDepth = uniforms.CurrentDepth });
            _commands.SetFramebuffer(_target);
            _commands.SetPipeline(_finePipeline ?? _programs!.Select(renderer.LastVisibilityDecisionSkipped).Pipeline);
            _commands.SetGraphicsResourceSet(0, renderer.CurrentSet!);
            if (_fine) _commands.SetGraphicsResourceSet(1, fx.Scene.TemporalHistory.DetailStore!.ReadSet(
                fx.Scene.TemporalHistory.WriteIndex));
            _commands.Draw(3);
        }
        _device.Submit(_commands);
        _device.WaitForIdle();
        float[] decisions = TemporalTextureIo.Read(_device, _decisions);
        float[] flags = TemporalTextureIo.Read(_device, _flags);
        float[] state = TemporalTextureIo.Read(_device,
            fx.Scene.TemporalHistory.Confidence(fx.Scene.TemporalHistory.WriteIndex));
        var sum = new double[13];
        var region = TemporalMotionClarityMeasure.DetailRegion;
        for (int y = region.Y0; y < region.Y1; y++)
            for (int x = region.X0; x < region.X1; x++)
            {
                int p = (y * TemporalMotionClarityStage.W + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    sum[c] += c == 3 ? decisions[p + c] % 2f : decisions[p + c];
                    sum[c + 4] += flags[p + c];
                }
                sum[8] += state[p];
                float stored = state[p + 1];
                sum[9] += stored < -0.5f ? (-1f - stored) % 2f : stored;
                sum[10] += state[p + 2];
                sum[11] += state[p + 3];
                if (decisions[p] < TemporalResolveTuning.ShimmerStillPixels) sum[12]++;
            }
        for (int c = 0; c < sum.Length; c++) sum[c] /= region.Area;
        int finePixels = 0;
        for (int p = 3; p < decisions.Length; p += 4) if (decisions[p] >= 2f) finePixels++;
        double fineShare = finePixels / (double)(decisions.Length / 4);
        return new Diagnostics(sum[0], sum[1], sum[2], sum[3], sum[4], sum[5], sum[6], sum[7],
            sum[8], sum[9], sum[10], sum[11], sum[12], fineShare);
    }

    public void Dispose()
    {
        _programs?.Dispose();
        _finePipeline?.Dispose();
        _fineShaders?.Dispose();
        _detailLayout?.Dispose();
        _commands.Dispose();
        _target.Dispose();
        _decisions.Dispose();
        _flags.Dispose();
    }
}
