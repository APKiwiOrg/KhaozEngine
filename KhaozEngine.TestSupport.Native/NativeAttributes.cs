using System.Collections.Generic;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

[XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.NativeFactDiscoverer", NativeTestGate.AssemblyName)]
[TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", NativeTestGate.AssemblyName)]
public sealed class NativeFactAttribute : FactAttribute, ITraitAttribute
{
    public NativeFactAttribute() => Skip = NativeTestGate.SkipReason();
}

[XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.NativeTheoryDiscoverer", NativeTestGate.AssemblyName)]
[TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", NativeTestGate.AssemblyName)]
public sealed class NativeTheoryAttribute : TheoryAttribute, ITraitAttribute
{
    public NativeTheoryAttribute() => Skip = NativeTestGate.SkipReason();
}

/// <summary>A native fact that only a Windows host collects, because the native suites refuse a skipped case.</summary>
[XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.WindowsNativeFactDiscoverer", NativeTestGate.AssemblyName)]
[TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", NativeTestGate.AssemblyName)]
public sealed class WindowsNativeFactAttribute : FactAttribute, ITraitAttribute
{
    public WindowsNativeFactAttribute() => Skip = NativeTestGate.SkipReason();
}

public sealed class NativeTraitDiscoverer : ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
        => [new("Category", "Native")];
}
