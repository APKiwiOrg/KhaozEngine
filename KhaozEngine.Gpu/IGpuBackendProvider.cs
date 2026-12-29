namespace KhaozEngine.Gpu
{
    /// <summary>What an <see cref="IGpuBackendProvider"/> hands back from a creation call, which throws rather than returning no device.</summary>
    public readonly record struct GpuProviderDevice(IGpuDevice Device);

    /// <summary>
    /// Everything a provider needs to create a WINDOWED device: the platform-native window handle the windowing
    /// package already built, the backbuffer size, and whether to present on the vertical blank.
    /// <para>
    /// A record rather than four parameters so a later backend need can be added in one place instead of on every
    /// implementation at once, and so the window handle keeps travelling as the single opaque value
    /// <see cref="GpuWindowHandle"/> already is.
    /// </para>
    /// </summary>
    /// <param name="Window">The native window handle to present to.</param>
    /// <param name="Width">Backbuffer width in pixels.</param>
    /// <param name="Height">Backbuffer height in pixels.</param>
    /// <param name="SyncToVerticalBlank">True to present on the vertical blank, false for immediate presentation.</param>
    public readonly record struct GpuWindowedDeviceRequest(
        GpuWindowHandle Window,
        uint Width,
        uint Height,
        bool SyncToVerticalBlank);

    /// <summary>
    /// One graphics backend that lives OUTSIDE <c>KhaozEngine.Gpu</c>, in its own opt-in package. Implemented by
    /// the package (<c>KhaozEngine.Gpu.Vulkan</c>, say) and handed to
    /// <see cref="GpuBackendProviders.Register"/> by the consuming app at startup, which is what lets
    /// <see cref="GpuDeviceContext"/> create a backend it cannot reference: the seam package cannot depend on a
    /// backend package without a cycle, so the backend arrives as data instead.
    /// <para>
    /// Registration is EXPLICIT on purpose. A <c>[ModuleInitializer]</c> in the backend package was rejected because
    /// the CLR loads an assembly lazily on first type reference, so the initializer may never run, silently and
    /// machine by machine. Reflection probing by assembly name was rejected too: trim and AOT hostile.
    /// </para>
    /// </summary>
    public interface IGpuBackendProvider
    {
        /// <summary>
        /// Whether THIS MACHINE can actually run the backend, as a functional probe rather than a guess. The
        /// answer is cached per backend for the process lifetime by
        /// <see cref="GpuBackendSelector.IsBackendSupported"/>, which is the only caller, so the probe may create
        /// and destroy a throwaway device to find out.
        /// <para>
        /// It must NEVER throw: a probe that blows up is reported as unsupported, because "we could not even ask"
        /// and "no" are the same answer to the settings screen and the fallback that consume it. Implementations
        /// answer for the machine only. A missing registration is a different fact entirely, is never asked here,
        /// and is answered by <see cref="GpuBackendProviders.Require"/> throwing (decision I2).
        /// </para>
        /// </summary>
        bool IsSupported();

        /// <summary>Creates a windowed device and swapchain under the context's process-wide creation gate, reports provider diagnostics and throws on failure. The caller decides whether to fall back. For borrowed Cocoa windows, create, resize and dispose the device on AppKit main while keeping the window and content view alive through any close retry. On definitive close, the native Metal backend keeps a borrowed layer installed and detaches a layer it created.</summary>
        GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request);

        /// <summary>
        /// Create an offscreen device with no swapchain, for the headless snapshot and golden paths. Called inside
        /// the same creation gate. Throws on failure, and headless creation never falls back: a headless run that
        /// quietly changed backend would file its golden images under the wrong backend.
        /// </summary>
        GpuProviderDevice CreateHeadless();
    }
}
