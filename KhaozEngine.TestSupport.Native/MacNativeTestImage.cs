using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Tests.Native;

internal sealed record MacNativeTestImage(string Rid, string Path, string Sha256, uint Abi)
{
    internal static MacNativeTestImage Read()
    {
        nint abi = NativeLibrary.GetExport(NativeLibraryGate.Require(), "khaoz_native_abi_version");
        if (DlAddr(abi, out ImageInfo image) == 0 || Marshal.PtrToStringUTF8(image.FileName) is not string path)
            throw new InvalidOperationException("Could not locate the loaded native image.");
        string fullPath = System.IO.Path.GetFullPath(path);
        using var stream = File.OpenRead(fullPath);
        return new(RuntimeInformation.RuntimeIdentifier, fullPath, Convert.ToHexStringLower(SHA256.HashData(stream)),
            NativeLibraryGate.Probe().ActualAbi!.Value);
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr", ExactSpelling = true)]
    static extern int DlAddr(nint address, out ImageInfo image);

    [StructLayout(LayoutKind.Sequential)]
    readonly struct ImageInfo
    {
        internal readonly nint FileName;
        readonly nint _baseAddress;
        readonly nint _symbol;
        readonly nint _symbolAddress;
    }
}
