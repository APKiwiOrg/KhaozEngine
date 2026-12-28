using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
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
        // No test runner sets this here, and this process runs one scenario with nothing beside it.
        CollectionIsolation.RunsAlone = true;
        TemporalSteadyFrameAllocationTests.PresentFrames(device, bloom, Console.WriteLine);
        Assert.Equal((ulong)(TemporalSteadyFrameAllocationTests.Warm + TemporalSteadyFrameAllocationTests.Measured),
            device.ReadPresentation().presents);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyRecorder(MetalWindowFrameFixture host)
    {
        using var device = host.Open(vsync: false, width: FrameHistoryRecorderGpuTests.Width,
            height: FrameHistoryRecorderGpuTests.Height);
        var tracked = new RecorderDrainTrackingDevice(device);
        FrameHistoryRecorderGpuTests.RecordClipAndScreenshot(tracked, tracked, () => tracked.WaitForIdleCalls, Console.WriteLine);
    }
}
