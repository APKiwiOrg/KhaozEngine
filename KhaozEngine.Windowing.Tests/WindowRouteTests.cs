using KhaozEngine.Probes.WindowSystem;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public class WindowRouteTests
{
    [Theory]
    [InlineData("silk", "silk")]
    [InlineData("native", "sdl")]
    [InlineData("sdl", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyAnExplicitProviderNamesAHost(string? provider, string? host) =>
        Assert.Equal(host, WindowRoute.RequestedHost(provider));

    [Theory]
    [InlineData("silk", true, "silk", "borrowed-handles", true)]
    [InlineData("silk", false, "silk", "borrowed-handles", true)]
    [InlineData("sdl", true, "sdl", "platform-window", true)]
    [InlineData("sdl", false, "sdl", "borrowed-handles", true)]
    [InlineData("silk", true, "sdl", "platform-window", false)]
    [InlineData("sdl", true, "silk", "borrowed-handles", false)]
    [InlineData("sdl", true, "sdl", "borrowed-handles", false)]
    [InlineData("sdl", false, "sdl", "platform-window", false)]
    [InlineData("silk", true, "silk", "platform-window", false)]
    [InlineData(null, true, "silk", "borrowed-handles", false)]
    public void ARunNeedsTheHostItAskedForAndThatHostsRoute(string? requested, bool candidate, string host, string route, bool serves) =>
        Assert.Equal(serves, new WindowRoute(host, route).Serves(requested, candidate));
}
