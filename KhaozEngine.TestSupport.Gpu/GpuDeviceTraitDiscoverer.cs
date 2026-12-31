using System.Collections.Generic;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Gives every GPU test the trait by which a landing takes it to its Mac.</summary>
public sealed class GpuDeviceTraitDiscoverer : ITraitDiscoverer
{
    internal const string TypeName = "KhaozEngine.Tests.Gpu.GpuDeviceTraitDiscoverer";
    internal const string AssemblyName = "KhaozEngine.TestSupport.Gpu";

    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
        => [new("GpuDevice", "Required")];
}
