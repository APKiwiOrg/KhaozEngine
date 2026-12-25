using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.TestKit;

namespace KhaozEngine.Tests.Gpu;

internal static class MetalTestProvider
{
    internal const string Variable = "KE_METAL_TEST_PROVIDER";

    internal static string? ExplicitMode { get; } = Parse(Environment.GetEnvironmentVariable(Variable));
    internal static bool RunsCpp => ExplicitMode != "control";
    static readonly IGpuBackendProvider? Control = RunsCpp ? null : KhaozEngineMetal.CreateControl();

    internal static void Prepare()
    {
        if (ExplicitMode is not null) GpuTestRegistration.RegisterMetal = Register;
        Register();
    }

    static void Register()
    {
        if (Control is null)
            KhaozEngineMetal.Register();
        else
            GpuBackendProviders.Register(GpuBackendKind.MetalNative, Control);
    }

    internal static IGpuDevice CreateHeadless()
        => GpuBackendProviders.Require(GpuBackendKind.MetalNative).CreateHeadless().Device;

    internal static string? Parse(string? value) => value switch
    {
        null or "" => null,
        "control" or "candidate" => value,
        _ => throw new ArgumentOutOfRangeException(Variable, value, "Select control or candidate."),
    };
}
