using System.Runtime.CompilerServices;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Registers native Metal at assembly load, so a filtered run of plain facts that never reaches the GPU gate still has it.</summary>
    internal static class MetalBackendRegistrationInitializer
    {
        [ModuleInitializer]
        internal static void RegisterNativeMetal()
        {
            if (!RendererPerfAssemblyAccess.OfflineVerifier) MetalBackendRegistration.EnsureRegistered();
        }
    }
}
