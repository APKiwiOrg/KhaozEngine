using KhaozEngine.Platform;
using Xunit;

namespace KhaozEngine.Tests.Platform;

public sealed class StandardStreamTests
{
    // Handle, GetFileType, last error, and whether Windows can ask it as a pipe.
    [Theory]
    [InlineData(0, 0u, 0, false, nameof(StandardStreamKind.Missing))]
    [InlineData(-1, 0u, 6, false, nameof(StandardStreamKind.Missing))]
    [InlineData(123, 0u, 6, false, nameof(StandardStreamKind.Missing))]
    [InlineData(123, 0u, 5, false, nameof(StandardStreamKind.Unknown))]
    [InlineData(123, 1u, 0, false, nameof(StandardStreamKind.File))]
    [InlineData(123, 0x8001u, 0, false, nameof(StandardStreamKind.File))]
    [InlineData(123, 2u, 0, false, nameof(StandardStreamKind.Device))]
    [InlineData(123, 3u, 0, true, nameof(StandardStreamKind.Pipe))]
    [InlineData(123, 3u, 0, false, nameof(StandardStreamKind.Socket))]
    public void A_Windows_handle_is_named_by_what_it_leads_to(int handle, uint fileType, int error, bool pipe, string expected)
        => Assert.Equal(expected, StandardStream.FromWindows(handle, fileType, error, pipe).ToString());

    [Theory]
    [InlineData(9, 0, nameof(StandardStreamKind.Missing))]
    [InlineData(5, 0, nameof(StandardStreamKind.Unknown))]
    [InlineData(0, 0x81A4, nameof(StandardStreamKind.File))]
    [InlineData(0, 0x1180, nameof(StandardStreamKind.Pipe))]
    [InlineData(0, 0x2190, nameof(StandardStreamKind.Device))]
    [InlineData(0, 0xC1ED, nameof(StandardStreamKind.Socket))]
    [InlineData(0, 0x41ED, nameof(StandardStreamKind.Unknown))]
    public void A_Unix_descriptor_is_named_by_what_it_leads_to(int error, int mode, string expected)
        => Assert.Equal(expected, StandardStream.FromUnix(error, mode).ToString());

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, "", true)]
    [InlineData(true, "wayland,x11", true)]
    [InlineData(true, "offscreen,x11", true)]
    [InlineData(true, "offscreen", false)]
    [InlineData(true, "Dummy", false)]
    [InlineData(false, null, false)]
    [InlineData(false, "x11", false)]
    public void Windows_need_a_graphic_session_and_a_driver_that_draws(bool graphicSession, string? videoDrivers, bool expected)
        => Assert.Equal(expected, DesktopSession.CanShowWindows(graphicSession, videoDrivers));
}
