using System;
using System.Runtime.InteropServices;
using System.Text;

namespace KhaozEngine.Platform;

/// <summary>What a standard stream of this process leads to.</summary>
internal enum StandardStreamKind
{
    Unknown,
    /// <summary>No handle, a closed one or one the system does not know.</summary>
    Missing,
    /// <summary>A console, a terminal or the null device.</summary>
    Device,
    /// <summary>The log of systemd, where a Linux desktop sends the output of what it starts.</summary>
    Journal,
    Socket,
    File,
    Pipe,
}

/// <summary>Asks the system what standard output and standard error are, which <see cref="Console.IsOutputRedirected"/> cannot tell.</summary>
internal static class StandardStream
{
    const int FileTypeUnknown = 0, FileTypeDisk = 1, FileTypeChar = 2, FileTypePipe = 3, FileTypeRemote = 0x8000;
    const int ErrorAccessDenied = 5, ErrorInvalidHandle = 6;
    const int BadDescriptor = 9;
    const int ModeType = 0xF000, ModePipe = 0x1000, ModeCharacter = 0x2000, ModeFile = 0x8000, ModeSocket = 0xC000;

    internal static StandardStreamKind Output => Read(1);
    internal static StandardStreamKind Error => Read(2);

    static StandardStreamKind Read(int descriptor)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? ReadWindows(descriptor == 1 ? WindowsConsoleHandle.Output : WindowsConsoleHandle.Error)
                : ReadUnix(descriptor);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return StandardStreamKind.Unknown;
        }
    }

    static StandardStreamKind ReadWindows(int id)
    {
        nint handle = GetStdHandle(id);
        uint type = GetFileType(handle);
        int error = Marshal.GetLastPInvokeError();
        // GetFileType calls a socket a pipe. A pipe that may not be asked is still a pipe.
        bool pipe = type == FileTypePipe && (GetNamedPipeInfo(handle, 0, 0, 0, 0)
            || Marshal.GetLastPInvokeError() == ErrorAccessDenied);
        return FromWindows(handle, type, error, pipe);
    }

    static StandardStreamKind ReadUnix(int descriptor)
    {
        if (ModeOffset(OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) is not { } mode)
            return StandardStreamKind.Unknown;
        Span<byte> stat = stackalloc byte[256];
        ref byte start = ref MemoryMarshal.GetReference(stat);
        int result = OperatingSystem.IsMacOS() ? fstat(descriptor, ref start) : statx(descriptor, "", 0x1000, 1, ref start);
        StandardStreamKind kind = FromUnix(result == 0 ? 0 : Marshal.GetLastPInvokeError(), BitConverter.ToUInt16(stat[mode..]));
        return kind == StandardStreamKind.Socket ? FromPeer(PeerPath(descriptor)) : kind;
    }

    /// <summary>Where the system puts the mode of a stream, or null where its answer has another layout.</summary>
    internal static int? ModeOffset(bool macOS, Architecture process) => (macOS, process) switch
    {
        // The plain fstat symbol of an x64 process still fills the layout from before 64-bit inodes.
        (true, Architecture.X64) => null,
        (true, _) => 4,
        // statx has one layout on every Linux architecture, stat does not.
        _ => 28,
    };

    /// <summary>The path a connected Unix socket leads to, empty for one without a name and null when the system does not tell.</summary>
    internal static string? PeerPath(int descriptor)
    {
        const int pathOffset = 2;
        Span<byte> address = stackalloc byte[128];
        int length = address.Length;
        if (getpeername(descriptor, ref MemoryMarshal.GetReference(address), ref length) != 0) return null;
        ReadOnlySpan<byte> path = address[pathOffset..Math.Clamp(length, pathOffset, address.Length)];
        int end = path.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? path : path[..end]);
    }

    /// <summary>Tells the journal, whose namespaces add a suffix to the folder, from a socket that a program reads.</summary>
    internal static StandardStreamKind FromPeer(string? path)
        => path?.StartsWith("/run/systemd/journal", StringComparison.Ordinal) == true
            ? StandardStreamKind.Journal : StandardStreamKind.Socket;

    internal static StandardStreamKind FromWindows(nint handle, uint fileType, int error, bool pipe)
        => handle is 0 or -1 ? StandardStreamKind.Missing : (fileType & ~FileTypeRemote) switch
        {
            FileTypeUnknown when error == ErrorInvalidHandle => StandardStreamKind.Missing,
            FileTypeDisk => StandardStreamKind.File,
            FileTypeChar => StandardStreamKind.Device,
            FileTypePipe => pipe ? StandardStreamKind.Pipe : StandardStreamKind.Socket,
            _ => StandardStreamKind.Unknown,
        };

    internal static StandardStreamKind FromUnix(int error, int mode) => error switch
    {
        BadDescriptor => StandardStreamKind.Missing,
        not 0 => StandardStreamKind.Unknown,
        _ => (mode & ModeType) switch
        {
            ModePipe => StandardStreamKind.Pipe,
            ModeCharacter => StandardStreamKind.Device,
            ModeFile => StandardStreamKind.File,
            ModeSocket => StandardStreamKind.Socket,
            _ => StandardStreamKind.Unknown,
        },
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint GetStdHandle(int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetFileType(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeInfo(nint handle, nint flags, nint outSize, nint inSize, nint maxInstances);

    [DllImport("libc", SetLastError = true)]
    static extern int fstat(int descriptor, ref byte stat);

    [DllImport("libc", SetLastError = true)]
    static extern int statx(int descriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, ref byte stat);

    [DllImport("libc", SetLastError = true)]
    static extern int getpeername(int descriptor, ref byte address, ref int length);
}
