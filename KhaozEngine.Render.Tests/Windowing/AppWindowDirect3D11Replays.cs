using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    [WindowsNativeFact]
    public async Task Direct3D11_follows_an_SDL_window_through_its_life() =>
        output.WriteLine(await Run("d3d11-life", "windows", fixture: false, backendPin: "d3d11-native"));

    [SupportedOSPlatform("windows")]
    internal static void ReplayDirect3D11Life()
    {
        using var window = new AppWindow("Direct3D 11 life", 320, 240) { BackgroundThrottle = BackgroundThrottlePolicy.Disabled };
        var device = Assert.IsType<D3D11GpuDevice>(window.GpuDevice);
        Assert.Equal("sdl", PlatformWindow.Host(window));
        ReportAdapter($"Direct3D 11 adapter: {window.AdapterDescription}");
        FollowWindowLife(window, device, () => device.LastPresentResultForTests);
    }
}
