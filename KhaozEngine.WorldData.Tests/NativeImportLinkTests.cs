using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed unsafe class NativeImportLinkTests
{
    [NativeFact]
    public void A_native_function_that_the_runtime_links_inside_a_window_allocates_nothing()
    {
        KhaozNative.khaoz_native_abi_version();
        Assert.Equal(0, AllocationMeasurement.Measure("a native call through its stub", CallThroughStub));
    }

    // Code that replaces a caller can go this way too, and the runtime then links a function that it has linked before.
    static void CallThroughStub()
    {
        delegate*<uint> call = &KhaozNative.khaoz_native_abi_version;
        call();
    }
}
