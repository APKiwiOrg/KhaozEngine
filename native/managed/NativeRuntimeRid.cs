using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal static class NativeRuntimeRid
{
    internal static string? CurrentAssetRid { get; } = OperatingSystem.IsLinux()
        ? GetLinuxAssetRid(RuntimeInformation.RuntimeIdentifier, RuntimeInformation.ProcessArchitecture, HasGlibc())
        : RuntimeInformation.RuntimeIdentifier;

    internal static string? GetLinuxAssetRid(string runtimeIdentifier, Architecture architecture, bool glibcAvailable)
    {
        if (!glibcAvailable || runtimeIdentifier.Contains("-musl", StringComparison.Ordinal)
            || runtimeIdentifier.StartsWith("alpine", StringComparison.Ordinal))
            return null;

        return architecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            _ => null,
        };
    }

    internal static bool IsPortableLinuxGlibcRid(string rid) => rid is "linux-x64" or "linux-arm64";

    private static bool HasGlibc()
        => NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "gnu_get_libc_release", out _);
}
