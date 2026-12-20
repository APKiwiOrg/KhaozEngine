using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Probes.WindowSystem;

sealed record NativeImage(string Rid, string Sha256, uint Abi)
{
    internal static NativeImage Read()
    {
        nint handle = NativeLibraryGate.Require();
        string path = OperatingSystem.IsWindows() ? WindowsPath(handle) : UnixPath(handle);
        using var image = File.OpenRead(path);
        return new(NativeRuntimeRid.CurrentAssetRid!, Convert.ToHexStringLower(SHA256.HashData(image)),
            KhaozNative.khaoz_native_abi_version());
    }

    static string WindowsPath(nint handle)
    {
        var path = new StringBuilder(32768);
        uint written = GetModuleFileName(handle, path, (uint)path.Capacity);
        if (written == 0 || written >= path.Capacity)
            throw new InvalidOperationException("Could not locate the loaded native image.");
        return path.ToString();
    }

    static string UnixPath(nint handle)
    {
        nint address = NativeLibrary.GetExport(handle, "khaoz_native_abi_version");
        int found = OperatingSystem.IsMacOS() ? DarwinDlAddr(address, out var image) : LinuxDlAddr(address, out image);
        if (found == 0 || Marshal.PtrToStringUTF8(image.FileName) is not string path)
            throw new InvalidOperationException("Could not locate the loaded native image.");
        return path;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint GetModuleFileName(nint handle, StringBuilder path, uint capacity);

    [DllImport("libdl.so.2", EntryPoint = "dladdr", ExactSpelling = true)]
    static extern int LinuxDlAddr(nint address, out ImageInfo image);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr", ExactSpelling = true)]
    static extern int DarwinDlAddr(nint address, out ImageInfo image);

    [StructLayout(LayoutKind.Sequential)]
    readonly struct ImageInfo
    {
        internal readonly nint FileName;
        readonly nint _baseAddress;
        readonly nint _symbol;
        readonly nint _symbolAddress;
    }
}
