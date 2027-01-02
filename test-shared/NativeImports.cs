using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KhaozEngine.Tests;

/// <summary>Links the native functions that a measured workload can call, before its allocation window opens.</summary>
internal static class NativeImports
{
    /// <summary>The classes with the imports. The scheduler runs every job in a floating point scope.</summary>
    static readonly string[] Classes =
    [
        "KhaozEngine.Native.Interop.KhaozNative, KhaozEngine.Native",
        "KhaozEngine.Determinism.FpNative, KhaozEngine.Determinism",
    ];

    // Type.GetType looks in the load context of its caller, so the call stands here and not in LINQ.
    static readonly Lazy<int> Linked = new(() => Classes.Count(static name => LinkAll(Type.GetType(name))));

    internal static void Link() => _ = Linked.Value;

    // The runtime makes the library name as a new string whenever it links a function. That is at the first call, and
    // again when the code that replaces the caller goes through a stub. A prelink makes the stub as well.
    static bool LinkAll(Type? imports)
    {
        if (imports is null) return false;   // not among the references of this test project
        foreach (MethodInfo function in imports.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            if (!function.Attributes.HasFlag(MethodAttributes.PinvokeImpl)) continue;
            try { Marshal.Prelink(function); }
            catch (EntryPointNotFoundException) { }   // a library without the domain of this function
            catch (Exception error) when (error is DllNotFoundException or InvalidOperationException) { return false; }
        }
        return true;
    }
}
