namespace KhaozEngine.Tests.Gpu;

/// <summary>Installs the test-selected Metal provider before discovery or direct fixture creation.</summary>
public static class MetalBackendRegistration
{
    public static void EnsureRegistered() => MetalTestProvider.Prepare();
}
