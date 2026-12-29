using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KhaozEngine.Render3D;

internal static partial class GltfRegularFile
{
    const ushort TypeMask = 0xf000;
    const ushort Regular = 0x8000;

    internal static string ResolveLinks(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            nint result = RealPath(path, 0);
            if (result == 0) throw UnixError(path);
            try { return Marshal.PtrToStringUTF8(result)!; }
            finally { Free(result); }
        }

        for (int links = 0; links < 40; links++)
        {
            string root = Path.GetPathRoot(path)!;
            string current = root;
            ReadOnlySpan<char> remaining = path.AsSpan(root.Length);
            while (!remaining.IsEmpty)
            {
                int separator = remaining.IndexOf(Path.DirectorySeparatorChar);
                bool last = separator < 0;
                current = Path.Join(current, last ? remaining : remaining[..separator]);
                remaining = last ? default : remaining[(separator + 1)..];
                FileSystemInfo info = last ? new FileInfo(current) : new DirectoryInfo(current);
                if (info.ResolveLinkTarget(returnFinalTarget: false) is not { } target) continue;
                path = Path.GetFullPath(Path.Join(target.FullName, remaining));
                break;
            }
            if (string.Equals(current, path, StringComparison.Ordinal)) return current;
        }
        throw new IOException($"Too many links resolving '{path}'.");
    }

    internal static SafeFileHandle Open(string path, string model) =>
        OperatingSystem.IsWindows() ? OpenWindows(path, model) : OpenUnix(path, model);

    static SafeFileHandle OpenUnix(string path, string model)
    {
        bool mac = OperatingSystem.IsMacOS();
        const int currentDirectory = -100;
        const int noFollow = 0x100;
        const int emptyPath = 0x1000;
        DarwinStat darwin = default;
        LinuxStatx linux = default;
        int result = mac ? Lstat(path, out darwin) : Statx(currentDirectory, path, noFollow, 1, out linux);
        if (result != 0) throw UnixError(path);
        ushort mode = mac ? darwin.Mode : linux.Mode;
        if ((mode & TypeMask) != Regular) throw NotRegular(model, path);

        // O_NONBLOCK protects against a replacement FIFO. macOS can disallow links in the whole path.
        const int darwinNoFollowAny = 0x20000000;
        const int darwinCloseOnExec = 0x01000000;
        const int darwinNonblock = 4;
        int descriptor = mac
            ? OpenUnixFile(path, darwinNoFollowAny | darwinCloseOnExec | darwinNonblock)
            : OpenLinuxFile(path);
        if (descriptor < 0) throw UnixError(path);
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            result = mac ? Fstat(handle, out darwin) : Statx(descriptor, "", emptyPath, 1, out linux);
            if (result != 0) throw UnixError(path);
            mode = mac ? darwin.Mode : linux.Mode;
            if ((mode & TypeMask) != Regular) throw NotRegular(model, path);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    static int OpenLinuxFile(string path)
    {
        const int closeOnExec = 0x80000;
        const int noFollow = 0x20000;
        const int nonblock = 0x800;
        const int pathOnly = 0x200000;
        const int directory = 0x10000;
        int parent = OpenUnixFile("/", pathOnly | directory | closeOnExec);
        if (parent < 0) return parent;
        string[] components = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            foreach (string component in components.AsSpan(0, components.Length - 1))
            {
                int next = OpenAt(parent, component, pathOnly | directory | noFollow | closeOnExec);
                if (next < 0) return next;
                Close(parent);
                parent = next;
            }
            return OpenAt(parent, components[^1], nonblock | noFollow | closeOnExec);
        }
        finally { Close(parent); }
    }

    static GltfImportStateException NotRegular(string model, string path) =>
        GltfExternalFiles.Refuse(GltfImportRefusal.ExternalFileNotRegular, model, path);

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

    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint RealPath(string path, nint buffer);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void Free(nint pointer);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenUnixFile(string path, int flags);

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int parent, string path, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int descriptor);

    [LibraryImport("libc", EntryPoint = "lstat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Lstat(string path, out DarwinStat stat);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int Fstat(SafeFileHandle file, out DarwinStat stat);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxStatx stat);

    static SafeFileHandle OpenWindows(string path, string model)
    {
        const FileAttributes refused = FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint;
        if ((File.GetAttributes(path) & refused) != 0) throw NotRegular(model, path);

        const uint genericRead = 0x80000000;
        const uint openReparsePoint = 0x00200000;
        const uint disk = 1;
        SafeFileHandle file = CreateFile(path, genericRead, FileShare.Read, 0, FileMode.Open, openReparsePoint, 0);
        try
        {
            if (file.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                throw error switch
                {
                    2 => new FileNotFoundException($"File '{path}' was not found.", path),
                    3 => new DirectoryNotFoundException($"Directory for '{path}' was not found."),
                    5 => new UnauthorizedAccessException($"Access to '{path}' was denied."),
                    _ => new IOException($"Could not open '{path}'.", new Win32Exception(error))
                };
            }
            if (GetFileType(file) != disk || (File.GetAttributes(file) & refused) != 0)
                throw NotRegular(model, path);
            if (!string.Equals(OpenedWindowsPath(file), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw GltfExternalFiles.Refuse(GltfImportRefusal.ExternalFileDenied, model, path);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    static unsafe string OpenedWindowsPath(SafeFileHandle file)
    {
        Span<char> path = stackalloc char[512];
        fixed (char* buffer = path)
        {
            uint size = GetFinalPathNameByHandle(file, buffer, (uint)path.Length, 0);
            if (size > path.Length)
            {
                path = new char[size];
                fixed (char* longBuffer = path)
                    size = GetFinalPathNameByHandle(file, longBuffer, (uint)path.Length, 0);
            }
            if (size == 0 || size >= path.Length)
                throw new IOException("Could not identify the opened glTF resource.", new Win32Exception(Marshal.GetLastPInvokeError()));
            path = path[..(int)size];
        }

        const string dosPrefix = @"\\?\";
        const string uncPrefix = @"\\?\UNC\";
        if (path.StartsWith(uncPrefix, StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[uncPrefix.Length..].ToString();
        return path.StartsWith(dosPrefix, StringComparison.Ordinal) ? path[dosPrefix.Length..].ToString() : path.ToString();
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(SafeFileHandle file);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);
}
