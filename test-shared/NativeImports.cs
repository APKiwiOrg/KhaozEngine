using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KhaozEngine.Tests;

/// <summary>Links every function of the native library before an allocation window opens.</summary>
internal static class NativeImports
{
    static readonly Lazy<bool> Linked = new(LinkAll);

    internal static void Link() => _ = Linked.Value;

    // The runtime hands our import resolver the library name as a new string whenever it links a function. That is at the
    // first call, and again when the code that replaces the caller goes through a stub. A prelink makes the stub as well.
    static bool LinkAll()
    {
        Type? imports = Type.GetType("KhaozEngine.Native.Interop.KhaozNative, KhaozEngine.Native");
        if (imports is null) return false;
        foreach (MethodInfo function in imports.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            if (!function.Attributes.HasFlag(MethodAttributes.PinvokeImpl)) continue;
            try { Marshal.Prelink(function); }
            catch (EntryPointNotFoundException) { continue; }   // a library without the domain of this function
            catch (InvalidOperationException) { return false; }   // no library for this host
        }
        return true;
    }
}
