using System;
using System.Collections.Immutable;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

[Collection("GpuBackendProvidersSerial")]
public sealed class RendererPerfRehearsalLegExecutionTests
{
    internal static RendererPerfReport Report(string preset, string leg)
    {
        var report = RendererPerfRehearsalExecutionTests.Report();
        var manifest = RendererPerfRehearsalManifestTests.Parse(RendererPerfRehearsalClassesTests.ManifestJson(preset, leg));
        var sample = report.Conditioning[0];
        ImmutableArray<RendererPerfFrameSample> Frames(int count, int first, int warmup) =>
            [.. Enumerable.Range(first, count).Select(i => sample with
            { FrameId = i, SequenceIndex = RendererPerfRecipe.SequenceIndex(i - warmup) })];
        report = report with
        {
            Manifest = manifest,
            Identity = report.Identity with
            {
                Backend = manifest.Execution.Backend,
                Adapter = "llvmpipe",
                VendorId = 0x10005u,
                DeviceId = 0,
                Os = "Linux"
            },
            Recipes = [.. manifest.Recipes.Select(r => report.Recipes[0] with { Identity = r })],
            Blocks = [.. manifest.Blocks.Select(b => new RendererPerfBlockReport(b,
                Frames(b.WarmupFrames, 0, b.WarmupFrames), Frames(b.MeasuredFrames, b.WarmupFrames, b.WarmupFrames), []))],
            Controls = [.. manifest.Controls.Select(c => report.Controls[0] with
            {
                Control = c, Warmup = Frames(c.WarmupFrames, 0, c.WarmupFrames),
                Measured = Frames(c.MeasuredFrames, c.WarmupFrames, c.WarmupFrames)
            })]
        };
        return RendererPerfExecutionEvidenceTests.WithTrace(report);
    }

    [Theory]
    [MemberData(nameof(RendererPerfRehearsalClassesTests.Classes), MemberType = typeof(RendererPerfRehearsalClassesTests))]
    public void Every_class_admits_software_refuses_hardware_and_keeps_its_correctness_verdict(string preset, string leg)
    {
        var report = Report(preset, leg);
        RendererPerfAdmission.Identity(report.Manifest, report.Identity);
        Assert.Throws<RendererPerfProtocolException>(() => RendererPerfAdmission.Identity(report.Manifest,
            report.Identity with { SoftwareAdapter = false, VendorId = 0x10de, DeviceId = 0x1eb8 }));
        Assert.Throws<RendererPerfProtocolException>(() => RendererPerfAdmission.Identity(report.Manifest,
            report.Identity with { SoftwareAdapter = null }));
        RendererPerfVerdict.RequireSuccess(new(report, null, null, []) { Certified = true });
        Assert.Throws<RendererPerfProtocolException>(() => RendererPerfVerdict.RequireSuccess(new(report, null, null, [])));
        var rig = new RendererPerfDriverTests.DriverRig(template: report) { Drift = true };
        var driven = rig.Run();
        Assert.Equal(report.Manifest.TotalFrameCount, rig.Frames.Count);
        Assert.False(driven.Assessment.ValidForPromotion);
        Assert.Contains(RendererPerfRehearsalPolicy.Reason, driven.Assessment.Reasons);
        Assert.DoesNotContain(driven.Assessment.Reasons, reason => reason.Contains("ClockOrWorkDrift", StringComparison.Ordinal));
        Assert.All(rig.Writes, write => Assert.False(write.Report.Assessment.ValidForPromotion));
    }

    [Fact]
    public void Adapter_policy_is_fail_closed_for_the_software_leg()
    {
        Assert.True(RendererPerfAdapterPolicy.Matches(RendererPerfExecutionClass.Rehearsal, true, "vulkan", 0, 0));
        Assert.False(RendererPerfAdapterPolicy.Matches(RendererPerfExecutionClass.Rehearsal, false, "vulkan", 0x10de, 0x1eb8));
        Assert.False(RendererPerfAdapterPolicy.Matches(RendererPerfExecutionClass.Performance, true, "vulkan", 0x10de, 0x1eb8));
        Assert.True(RendererPerfAdapterPolicy.Matches(RendererPerfExecutionClass.Performance, false, "vulkan", 0x10de, 0x1eb8));
        Assert.False(RendererPerfAdapterPolicy.Matches(RendererPerfExecutionClass.Rehearsal, true, "metal", 0, 0));
    }
}
