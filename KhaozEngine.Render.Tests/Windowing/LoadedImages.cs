using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace KhaozEngine.Tests.Windowing;

/// <summary>The native images this process has loaded.</summary>
internal static class LoadedImages
{
    /// <summary>The file names that start with one of these library names, with or without the lib prefix.</summary>
    internal static string[] Named(params string[] libraries) =>
        [.. Paths().Select(path => Path.GetFileName(path)).Where(name => libraries.Any(library =>
            name.StartsWith(library, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("lib" + library, StringComparison.Ordinal))).Distinct()];

    static string[] Paths()
    {
        if (!OperatingSystem.IsMacOS())
            return [.. Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(module => module.FileName)];
        // .NET lists only the main module on macOS.
        var paths = new string[ImageCount()];
        for (int i = 0; i < paths.Length; i++) paths[i] = Marshal.PtrToStringUTF8(ImageName((uint)i)) ?? "";
        return paths;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "_dyld_image_count", ExactSpelling = true)]
    static extern uint ImageCount();

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "_dyld_get_image_name", ExactSpelling = true)]
    static extern nint ImageName(uint index);
}
