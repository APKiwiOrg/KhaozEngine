using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KhaozEngine.Render3D;

internal static partial class GltfRegularFile
{
    internal static SafeFileHandle Open(string path, string model)
    {
        bool windows = OperatingSystem.IsWindows();
        SafeFileHandle file = windows ? File.OpenHandle(path, share: FileShare.Read) : OpenUnix(path);
        try
        {
            const uint disk = 1;
            if (windows ? GetFileType(file) != disk : !IsRegularUnix(file, path))
                throw GltfExternalFiles.Refuse(GltfImportRefusal.ExternalFileNotRegular, model, path);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    static SafeFileHandle OpenUnix(string path)
    {
        const int macCloseOnExec = 0x01000000;
        const int macNonblock = 0x00000004;
        const int linuxCloseOnExec = 0x00080000;
        const int linuxNonblock = 0x00000800;
        // A FIFO must not block while we open it for the handle's file type check.
        int flags = OperatingSystem.IsMacOS() ? macCloseOnExec | macNonblock : linuxCloseOnExec | linuxNonblock;
        int descriptor = OpenUnixFile(path, flags);
        if (descriptor < 0) throw UnixError(path);
        return new SafeFileHandle(descriptor, ownsHandle: true);
    }

    static bool IsRegularUnix(SafeFileHandle file, string path)
    {
        const ushort typeMask = 0xf000;
        const ushort regular = 0x8000;
        if (OperatingSystem.IsMacOS())
        {
            if (Fstat(file, out var stat) != 0) throw UnixError(path);
            return (stat.Mode & typeMask) == regular;
        }

        const int emptyPath = 0x1000;
        const uint statxType = 1;
        if (Statx(file, "", emptyPath, statxType, out var linux) != 0) throw UnixError(path);
        return (linux.Mode & typeMask) == regular;
    }

    static Exception UnixError(string path) => Marshal.GetLastPInvokeError() switch
    {
        2 when !Directory.Exists(Path.GetDirectoryName(path)) => new DirectoryNotFoundException($"Directory for '{path}' was not found."),
        2 => new FileNotFoundException($"File '{path}' was not found.", path),
        20 => new DirectoryNotFoundException($"Directory for '{path}' was not found."),
        1 or 13 => new UnauthorizedAccessException($"Access to '{path}' was denied."),
        int error => new IOException($"Could not open '{path}'.", new Win32Exception(error))
    };

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    struct DarwinStat { [FieldOffset(4)] internal ushort Mode; }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct LinuxStatx { [FieldOffset(28)] internal ushort Mode; }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnixFile(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int Fstat(SafeFileHandle file, out DarwinStat stat);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(SafeFileHandle file, string path, int flags, uint mask, out LinuxStatx stat);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(SafeFileHandle file);
}
