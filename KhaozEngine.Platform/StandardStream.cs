using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Platform;

/// <summary>What a standard stream of this process leads to.</summary>
internal enum StandardStreamKind
{
    Unknown,
    /// <summary>No handle, a closed one or one the system does not know.</summary>
    Missing,
    /// <summary>A console, a terminal or the null device.</summary>
    Device,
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
        Span<byte> stat = stackalloc byte[256];
        ref byte start = ref MemoryMarshal.GetReference(stat);
        // statx has one layout on every Linux architecture, stat does not.
        (int result, int mode) = OperatingSystem.IsMacOS()
            ? (fstat(descriptor, ref start), 4)
            : (statx(descriptor, "", 0x1000, 1, ref start), 28);
        return FromUnix(result == 0 ? 0 : Marshal.GetLastPInvokeError(), BitConverter.ToUInt16(stat[mode..]));
    }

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
}
