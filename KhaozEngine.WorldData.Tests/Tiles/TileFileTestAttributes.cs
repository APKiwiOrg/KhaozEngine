using System;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.WorldData;

/// <summary>A native fact about POSIX files that a Windows host does not collect, because the native suites refuse a skipped case.</summary>
[XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.PosixNativeFactDiscoverer", "KhaozEngine.TestSupport.Native")]
[TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", "KhaozEngine.TestSupport.Native")]
internal sealed class PosixTileFileFactAttribute : FactAttribute, ITraitAttribute
{
    public PosixTileFileFactAttribute(bool requiresPermissionDenial = false) =>
        Skip = requiresPermissionDenial && Environment.IsPrivilegedProcess
            ? "A privileged POSIX process bypasses the test file's access restrictions."
            : new NativeFactAttribute().Skip;
}

[XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.NativeTheoryDiscoverer", "KhaozEngine.TestSupport.Native")]
[TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", "KhaozEngine.TestSupport.Native")]
internal sealed class TileSaveLinkTheoryAttribute : TheoryAttribute, ITraitAttribute
{
    public TileSaveLinkTheoryAttribute() =>
        Skip = OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess
            ? "This Windows test requires privileges to create symbolic links."
            : new NativeTheoryAttribute().Skip;
}
