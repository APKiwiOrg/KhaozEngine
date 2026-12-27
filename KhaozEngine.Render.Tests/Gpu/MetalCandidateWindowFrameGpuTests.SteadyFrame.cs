using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    public Task PresentingASteadyTemporalFrameAllocatesNothing() => Run("steady-present");

    [MetalWindowFixtureFact]
    public Task PresentingASteadyTemporalFrameWithBloomAllocatesNothing() => Run("steady-present-bloom");

    [MetalWindowFixtureFact]
    public Task TheFrameRecorderKeepsTheClipAndTheScreenshot() => Run("recorder");

    [SupportedOSPlatform("macos")]
    static void VerifySteadyPresent(MetalWindowFrameFixture host, bool bloom)
    {
        using var device = host.Open(vsync: false, width: 320, height: 180);
        TemporalSteadyFrameAllocationTests.PresentFrames(device, bloom, Console.WriteLine);
        Assert.Equal((ulong)(TemporalSteadyFrameAllocationTests.Warm + TemporalSteadyFrameAllocationTests.Measured),
            device.ReadPresentation().presents);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyRecorder(MetalWindowFrameFixture host)
    {
        using var device = host.Open(vsync: false, width: FrameHistoryRecorderGpuTests.Width,
            height: FrameHistoryRecorderGpuTests.Height);
        FrameHistoryRecorderGpuTests.RecordClipAndScreenshot(device,
            Assert.IsAssignableFrom<IGpuSwapchainCapture>(device), () => device.Counters.DrainCount, Console.WriteLine);
    }
}
