using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Serializes tests that arm a validation lever in the process environment.</summary>
    [CollectionDefinition("ValidationLoggingProcessSerial", DisableParallelization = true)]
    public sealed class ValidationLoggingProcessSerialCollection { }

    /// <summary>The validation console configuration is applied once per process, whichever load of this assembly runs.</summary>
    [Collection("ValidationLoggingProcessSerial")]
    public sealed class GpuValidationConsoleLoggingLoadTests
    {
        [Fact]
        [Trait("Issue", "2084")]
        public void AnArmedCopyOfThisAssemblyInAnotherLoadContextKeepsTheProcessLogger()
        {
            LogManager? before = Log.Manager;
            string? lever = Environment.GetEnvironmentVariable(VulkanValidation.EnvVarName);
            var context = new AssemblyLoadContext("validation logging probe", isCollectible: true);
            try
            {
                Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, "1");
                Assembly copy = context.LoadFromAssemblyPath(typeof(GpuValidationConsoleLoggingLoadTests).Assembly.Location);
                RuntimeHelpers.RunModuleConstructor(copy.ManifestModule.ModuleHandle);
                Assert.Same(before, Log.Manager);
            }
            finally
            {
                Environment.SetEnvironmentVariable(VulkanValidation.EnvVarName, lever);
                context.Unload();
            }
        }
    }
}
