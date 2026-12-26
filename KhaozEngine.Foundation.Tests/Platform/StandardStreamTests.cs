using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
    [InlineData("/run/systemd/journal/stdout", nameof(StandardStreamKind.Journal))]
    [InlineData("/run/systemd/journal.games/stdout", nameof(StandardStreamKind.Journal))]
    [InlineData("/tmp/run/systemd/journal/stdout", nameof(StandardStreamKind.Socket))]
    [InlineData("", nameof(StandardStreamKind.Socket))]
    [InlineData(null, nameof(StandardStreamKind.Socket))]
    public void Only_the_peer_tells_the_journal_from_another_socket(string? path, string expected)
        => Assert.Equal(expected, StandardStream.FromPeer(path).ToString());

    [Fact]
    public void A_connected_Unix_socket_tells_the_path_of_its_peer()
    {
        if (OperatingSystem.IsWindows()) return;
        string path = Path.Combine(Path.GetTempPath(), $"ke-{Guid.NewGuid():N}");
        try
        {
            using var service = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            service.Bind(new UnixDomainSocketEndPoint(path));
            service.Listen();
            using var program = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            program.Connect(new UnixDomainSocketEndPoint(path));
            using Socket reader = service.Accept();

            Assert.Equal(path, StandardStream.PeerPath((int)program.Handle));
            Assert.Equal("", StandardStream.PeerPath((int)reader.Handle));
            Assert.Null(StandardStream.PeerPath((int)service.Handle));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true, Architecture.Arm64, 4)]
    [InlineData(true, Architecture.X64, null)]
    [InlineData(false, Architecture.X64, 28)]
    [InlineData(false, Architecture.Arm64, 28)]
    public void The_mode_is_read_only_where_its_place_is_known(bool macOS, Architecture process, int? expected)
        => Assert.Equal(expected, StandardStream.ModeOffset(macOS, process));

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
