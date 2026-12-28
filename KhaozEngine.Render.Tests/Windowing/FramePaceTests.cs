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
        pace.WaitAfter(new(RenderAndPresent: true, capHz), device, 0, 0);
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
            now += pace.WaitAfter(new(RenderAndPresent: true, CapHz: 144), device, begun, now);
            Assert.Equal(device.Shows ? 1.0 / 144 : 1.0 / 60, now - begun, 9);
        }
    }

    [Fact]
    public void The_display_is_asked_again_after_a_shown_frame()
    {
        var device = new PresentCountDevice();
        int displayHz = 60;
        var pace = new FramePace(() => displayHz);
        foreach (bool shown in new[] { false, true, false })
        {
            device.Shows = shown;
            device.Present();
            pace.WaitAfter(new(RenderAndPresent: true, CapHz: 0), device, 0, 0);
            displayHz = 120;
        }
        Assert.Equal(120, pace.Hz);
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
