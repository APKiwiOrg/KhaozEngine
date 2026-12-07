using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Tests.Native;

internal static class NativePhysicsLoadProof
{
    internal static void WriteIfRequested(nint library)
    {
        if (Environment.GetEnvironmentVariable("KE_PHYSICS_LOAD_PROOF") is not { Length: > 0 } output)
            return;

        nint export = NativeLibrary.GetExport(library, "khaoz_native_abi_version");
        string path = Path.GetFullPath(OperatingSystem.IsWindows() ? WindowsPath(export) : UnixPath(export));
        using var image = File.OpenRead(path);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(image));
        uint abi = NativeLibraryGate.Probe().ActualAbi!.Value;
        string rid = NativeRuntimeRid.CurrentAssetRid ?? throw new InvalidOperationException("Unknown native image RID.");
        File.WriteAllText(output, JsonSerializer.Serialize(new { rid, path, sha256, abi, pid = Environment.ProcessId }));
    }

    private static string UnixPath(nint export)
    {
        if (OperatingSystem.IsMacOS())
            return MacNativeTestImage.Read().Path;
        if (OperatingSystem.IsLinux() && LinuxDlAddr(export, out var image) != 0 &&
            Marshal.PtrToStringUTF8(image.FileName) is string path)
            return path;
        throw new InvalidOperationException("Could not identify the loaded native image.");
    }

    private static string WindowsPath(nint export)
    {
        const uint fromAddress = 4;
        const uint unchangedReferenceCount = 2;
        if (!GetModuleHandleEx(fromAddress | unchangedReferenceCount, export, out nint module))
            throw new InvalidOperationException("Could not identify the loaded native module.");
        var path = new char[32768];
        int length = GetModuleFileName(module, path, path.Length);
        return length > 0 && length < path.Length
            ? new string(path, 0, length)
            : throw new InvalidOperationException("Could not identify the loaded native module path.");
    }

    [DllImport("libdl.so.2", EntryPoint = "dladdr", ExactSpelling = true)]
    private static extern int LinuxDlAddr(nint address, out ImageInfo image);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleExW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetModuleHandleEx(uint flags, nint address, out nint module);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetModuleFileName(nint module, [Out] char[] name, int length);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ImageInfo
    {
        internal readonly nint FileName;
        private readonly nint _baseAddress;
        private readonly nint _symbol;
        private readonly nint _symbolAddress;
    }
}
