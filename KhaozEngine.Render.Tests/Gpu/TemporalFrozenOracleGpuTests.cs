using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using D = KhaozEngine.Tests.Gpu.TemporalVisibilityFrozenDClosure;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalFrozenOracleGpuTests(ITestOutputHelper output) : TemporalResolveGpuFacts
{
    [GpuTheory]
    [InlineData(false, false, TemporalUpscale.Native)]
    [InlineData(false, true, TemporalUpscale.Native)]
    [InlineData(false, true, TemporalUpscale.Quality)]
    [InlineData(true, false, TemporalUpscale.Native)]
    [InlineData(true, true, TemporalUpscale.Native)]
    [InlineData(true, true, TemporalUpscale.Quality)]
    public void TranslatedResolveMatchesTheOriginalFrozenHistory(bool ordered, bool split, TemporalUpscale preset)
    {
        const int iw = 96, ih = 60, frames = 4, tile = 6;
        int dw = preset == TemporalUpscale.Native ? iw : iw * 3 / 2;
        int dh = preset == TemporalUpscale.Native ? ih : ih * 3 / 2;
        using var context = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = context.GpuDevice;
        var entry = split ? TemporalResolveEntry.Split : TemporalResolveEntry.Fused;
        TemporalResolvePrecision precision = TemporalResolvePrecisionPolicy.For(device);
        D.Lock release = ordered ? D.Lock.Ordered : D.Lock.Precise;
        TemporalFrozenOraclePrograms.Input Role(D.Role role) => TemporalFrozenOraclePrograms.Ordinary(role, precision, release);
        var originalDraws = new TemporalFrozenOracleDraws();
        var translatedDraws = new TemporalFrozenOracleDraws();
        using var originalDevice = originalDraws.UseOn(device, Enum.GetValues<D.Role>().Select(Role), original: true);
        using var translatedDevice = translatedDraws.UseOn(device, Enum.GetValues<D.Role>().Select(Role));
        using var original = new TemporalResolveRig(iw, ih, dw, dh, SceneNdc, device: originalDevice,
            programs: target => TemporalTestResolve.Frozen(target, release));
        using var translated = new TemporalResolveRig(iw, ih, dw, dh, SceneNdc, device: translatedDevice,
            programs: target => TemporalTestResolve.Frozen(target, release));
        using var retired = GpuRetireQueue.Create(device);
        original.Renderer.SelectEntry(entry, retired);
        translated.Renderer.SelectEntry(entry, retired);
        using var signal = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(iw, ih,
            GpuPixelFormat.R8UNorm, GpuTextureUsage.Sampled));

        TemporalFrozenOraclePrograms.Input[] expected = entry == TemporalResolveEntry.Fused
            ? [Role(D.Role.Resolve), Role(D.Role.DepthStore)]
            : [Role(D.Role.Prepare), Role(preset == TemporalUpscale.Native ? D.Role.AccumulateDisplay : D.Role.Accumulate)];
        output.WriteLine($"{device.Backend} on {device.Capabilities.DeviceName}, {release} {precision} {entry} {preset}, {frames} frames");
        var random = new Random(5501);
        var levels = new int[(iw / tile) * (ih / tile)];
        var designs = new int[5];
        int phases = TemporalJitter.PhaseCount(TemporalResolveMath.DisplayOverInternal(dw, dh, iw, ih));
        for (int frame = 0; frame < frames; frame++)
        {
            var input = TemporalVisibilityResolveAbGpuTests.MakeThresholdFrame(random, frame, iw, ih, dw, dh, levels, designs);
            device.UpdateTexture(signal, input.Visibility, 0, 0, iw, ih);
            var uniforms = TemporalResolveMath.BuildUniforms(Still, Still, TemporalJitter.Offset(frame, phases), iw, ih, dw, dh, frame > 0);
            var submitted = new List<RecordingGpuCommandList.Step>();
            Run(original, submitted);
            originalDraws.RequireSubmitted(submitted, device.Backend, output, report: false, original: true, expected);
            submitted.Clear();
            Run(translated, submitted);
            translatedDraws.RequireSubmitted(submitted, device.Backend, output, report: frame == 0, original: false, expected);
            TemporalHistorySample.Exact(frame, "frozen oracle", TemporalHistorySample.Read(original), TemporalHistorySample.Read(translated));
            original.History.MarkValidAfterFrame();
            translated.History.MarkValidAfterFrame();

            void Run(TemporalResolveRig rig, List<RecordingGpuCommandList.Step>? steps)
            {
                rig.Fill(input.Colour, input.Colour, input.Motion);
                rig.FillDepth(input.Ndc);
                rig.BeginFrame();
                if (frame > 0)
                    rig.FillHistory(input.HistoryColour, input.HistoryState, (x, y) => input.PreviousDepth[y * iw + x]);
                rig.Resolve(uniforms, signal, submittedSteps: steps);
                Assert.Equal(entry, rig.Renderer.LastEntry);
            }
        }
        Assert.Contains(TemporalHistorySample.Read(original).Visibility, value => value < byte.MaxValue);
    }
}
