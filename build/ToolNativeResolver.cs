using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Loader;

namespace KhaozEngine.Tooling;

internal static class ToolNativeResolver
{
    // Silk.NET 2.x can miss the portable RID on Linux. https://github.com/dotnet/Silk.NET/issues/2610
    [ModuleInitializer]
    internal static void Register()
    {
        if (OperatingSystem.IsLinux() && PathResolver.Default is DefaultPathResolver resolver)
            resolver.Resolvers.Insert(1, ResolvePortableNative);
    }

    private static IEnumerable<string> ResolvePortableNative(string name)
    {
        if (name == Path.GetFileName(name))
            yield return Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", name);
    }
}
