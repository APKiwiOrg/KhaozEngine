using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using Microsoft.Win32.SafeHandles;

namespace KhaozEngine.Gpu.Qualification;

public sealed record NativeModuleIdentity(string Path, string Sha256, string RuntimeIdentifier, uint ActualAbi, uint ExpectedAbi)
{
    internal static NativeModuleIdentity Read()
    {
        nint handle = NativeLibraryGate.Require();
        var abi = NativeLibraryGate.Probe();
        using var image = File.OpenRead(OperatingSystem.IsWindows() ? NativeModulePath.Windows(handle) : NativeModulePath.Unix(handle));
        string path = OperatingSystem.IsWindows() ? NativeModulePath.WindowsFinalPath(image.SafeFileHandle) : image.Name;
        return new(path, Convert.ToHexStringLower(SHA256.HashData(image)), abi.RuntimeIdentifier, abi.ActualAbi!.Value, abi.ExpectedAbi);
    }
}

internal static unsafe partial class NativeModulePath
{
    internal static string Windows(nint module)
    {
        Span<char> buffer = stackalloc char[32768];
        fixed (char* path = buffer)
            return ReadWindowsPath(buffer, GetModuleFileName(module, path, (uint)buffer.Length));
    }

    internal static string WindowsFinalPath(SafeFileHandle image)
    {
        Span<char> buffer = stackalloc char[32768];
        string path;
        fixed (char* destination = buffer)
            path = ReadWindowsPath(buffer, GetFinalPathNameByHandle(image, destination, (uint)buffer.Length, 0));
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path[4..];
        return path;
    }

    static string ReadWindowsPath(Span<char> buffer, uint length) => length > 0 && length < buffer.Length
        ? new(buffer[..(int)length]) : throw new IOException("Could not locate the loaded native module.");

    internal static string Unix(nint module)
    {
        nint address = NativeLibrary.GetExport(module, "khaoz_native_abi_version");
        bool mac = OperatingSystem.IsMacOS();
        int found = mac ? DarwinDladdr(address, out var info) : LinuxDladdr(address, out info);
        if (found == 0 || Marshal.PtrToStringUTF8(info.FileName) is not string filename)
            throw new IOException("Could not locate the loaded native module.");

        nint resolved = mac ? DarwinRealpath(filename, 0) : LinuxRealpath(filename, 0);
        if (resolved == 0) throw new IOException("Could not canonicalize the loaded native module path.");
        try { return Marshal.PtrToStringUTF8(resolved)!; }
        finally
        {
            if (mac) DarwinFree(resolved);
            else LinuxFree(resolved);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW")]
    private static partial uint GetModuleFileName(nint module, char* fileName, uint capacity);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW")]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle image, char* fileName, uint capacity, uint flags);

    [LibraryImport("libdl.so.2", EntryPoint = "dladdr")]
    private static partial int LinuxDladdr(nint address, out ImageInfo info);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr")]
    private static partial int DarwinDladdr(nint address, out ImageInfo info);

    [LibraryImport("libc.so.6", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint LinuxRealpath(string path, nint resolved);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint DarwinRealpath(string path, nint resolved);

    [LibraryImport("libc.so.6", EntryPoint = "free")]
    private static partial void LinuxFree(nint address);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "free")]
    private static partial void DarwinFree(nint address);

    [StructLayout(LayoutKind.Sequential)]
    struct ImageInfo
    {
        internal nint FileName;
        nint _baseAddress;
        nint _symbolName;
        nint _symbolAddress;
    }
}
