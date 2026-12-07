using System;
using KhaozEngine.Native.Interop;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

internal static class NativeTestGate
{
    internal const string AssemblyName = "KhaozEngine.TestSupport.Native";
    private const string Variable = "KE_NATIVE_TESTS";

    internal static string? SkipReason()
        => Environment.GetEnvironmentVariable(Variable) is null ? $"Set {Variable}=1 to run native tests." : null;

    internal static void Require()
    {
        string? value = Environment.GetEnvironmentVariable(Variable);
        if (value is null)
            return;
        if (value != "1")
            throw new ArgumentOutOfRangeException(Variable, value, $"Set {Variable} to 1 or leave it unset.");
        NativePhysicsLoadProof.WriteIfRequested(NativeLibraryGate.Require());
    }

    internal static ExceptionAggregator Check(string? skipReason, ExceptionAggregator parent)
    {
        var exceptions = new ExceptionAggregator(parent);
        if (string.IsNullOrEmpty(skipReason) && !exceptions.HasExceptions)
            exceptions.Run(Require);
        return exceptions;
    }
}
