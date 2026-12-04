using System.Reflection;
using System.Runtime.CompilerServices;
using KhaozEngine.Tests.Gpu;
using Xunit;

#if !KE_VULKAN_SUITE_SERIALIZED_REPORTING
[assembly: TestFramework("KhaozEngine.Tests.Gpu.VulkanSuiteFramework", "KhaozEngine.TestSupport.Gpu")]
#endif

namespace KhaozEngine.Tests.Gpu;

internal static class VulkanSuiteTestHost
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // Direct child probes exercise the same library wiring as an external process.
        if (Assembly.GetEntryAssembly() != typeof(VulkanSuiteTestHost).Assembly)
        {
            VulkanTestProvider.Prepare();
            if (MetalSuiteObservation.UsesSelectedProvider(typeof(VulkanSuiteTestHost).Assembly.GetName().Name)
                && MetalTestProvider.ExplicitMode is not null)
                MetalTestProvider.Prepare();
        }
    }
}
