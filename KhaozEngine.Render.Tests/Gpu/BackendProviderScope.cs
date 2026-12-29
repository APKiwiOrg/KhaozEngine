using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Swaps one backend provider for a test and restores the previous one, which may be a real provider.</summary>
    internal sealed class BackendProviderScope : IDisposable
    {
        readonly GpuBackendKind _backend;
        readonly IGpuBackendProvider? _previous;

        internal BackendProviderScope(GpuBackendKind backend, IGpuBackendProvider? provider)
        {
            _backend = backend;
            GpuBackendProviders.TryGet(backend, out _previous);
            if (provider is null) GpuBackendProviders.Unregister(backend);
            else GpuBackendProviders.Register(backend, provider);
        }

        public void Dispose()
        {
            if (_previous is null) GpuBackendProviders.Unregister(_backend);
            else GpuBackendProviders.Register(_backend, _previous);
        }
    }
}
