using KhaozEngine.Gpu.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

[Trait("Issue", "2399")]
public sealed class FramePaceTests
{
    [Theory]
    [InlineData(true, 0, 120, 0)]
    [InlineData(true, 144, 120, 144)]
    [InlineData(false, 0, 120, 120)]
    [InlineData(false, 144, 120, 120)]
    [InlineData(false, 30, 120, 30)]
    [InlineData(false, 0, 0, FramePace.UnknownDisplayHz)]
    public void A_frame_the_device_did_not_present_is_held_to_the_display(bool shown, int capHz, int displayHz, int expected)
    {
        var device = new PresentCountDevice { Shows = shown };
        var pace = new FramePace(() => displayHz);
        device.Present();
        pace.Follow(new(RenderAndPresent: true, capHz), device, begun: 0);
        Assert.Equal(expected, pace.Hz);
    }

    [Fact]
    public void Each_frame_is_held_to_its_own_cap_when_the_cap_changes_every_frame()
    {
        var device = new PresentCountDevice();
        var pace = new FramePace(() => 60);
        double now = 0;
        for (int frame = 0; frame < 8; frame++)
        {
            double begun = now;
            device.Shows = frame % 2 == 0;
            device.Present();
            now += 0.001;
            pace.Follow(new(RenderAndPresent: true, CapHz: 144), device, begun);
            now += pace.WaitBeforeNext(now);
            Assert.Equal(device.Shows ? 1.0 / 144 : 1.0 / 60, now - begun, 9);
        }
    }

    [Fact]
    public void A_covered_window_follows_the_display_it_moves_to()
    {
        var device = new PresentCountDevice { Shows = false };
        int displayHz = 0;
        var pace = new FramePace(() => displayHz);
        foreach (int hz in new[] { 120, 60 })
        {
            displayHz = hz;
            device.Present();
            pace.Follow(new(RenderAndPresent: true, CapHz: 0), device, begun: 0);
            Assert.Equal(hz, pace.Hz);
        }
    }
}

/// <summary>A device whose window shows its frames or not.</summary>
internal sealed class PresentCountDevice : FakeGpuDevice, IGpuPresentCount
{
    ulong _presents;

    internal PresentCountDevice() => OnPresent = () => { if (Shows) _presents++; };

    internal bool Shows { get; set; } = true;

    ulong IGpuPresentCount.Presents => _presents;
}
