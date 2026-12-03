using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using Silk.NET.Core.Loader;

namespace KhaozEngine.Tooling;

internal static class ToolNativeResolver
{
    // Silk.NET 2.x can miss the portable RID on Linux. https://github.com/dotnet/Silk.NET/issues/2610
    [ModuleInitializer]
    internal static void Register()
    {
        if (!OperatingSystem.IsLinux() || PathResolver.Default is not DefaultPathResolver resolver)
            return;

        if (NativeRuntimeRid.CurrentAssetRid is null)
        {
            // Silk.NET can fall back from Alpine to a glibc RID.
            resolver.Resolvers.Remove(DefaultPathResolver.RuntimesFolderResolver);
            resolver.Resolvers.Remove(DefaultPathResolver.NativePackageResolver);
        }
        resolver.Resolvers.Insert(1, ResolveLinuxNative);
    }

    private static IEnumerable<string> ResolveLinuxNative(string name)
    {
        if (name != Path.GetFileName(name))
            yield break;

        string runtimeRid = RuntimeInformation.RuntimeIdentifier;
        string? portableRid = NativeRuntimeRid.CurrentAssetRid;
        if (portableRid is not null || !NativeRuntimeRid.IsPortableLinuxGlibcRid(runtimeRid))
            yield return NativePath(runtimeRid, name);
        if (portableRid is not null && portableRid != runtimeRid)
            yield return NativePath(portableRid, name);
    }

    private static string NativePath(string rid, string name)
        => Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", name);
}
