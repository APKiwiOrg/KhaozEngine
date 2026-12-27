namespace KhaozEngine.Gpu
{
    /// <summary>
    /// The graphics backend the engine runs on. Selection is centralized in <see cref="GpuBackendSelector"/>, and
    /// the active backend is exposed on <see cref="GpuDeviceContext.Backend"/>. <see cref="VulkanNative"/> and
    /// <see cref="MetalNative"/> are the live members, which arrive through <see cref="GpuBackendProviders"/>.
    /// Every other member is retired (<see cref="GpuBackendSelector.IsRetired"/>).
    /// </summary>
    /// <remarks>
    /// Members are APPEND-ONLY and pinned to explicit values, because games persist them. A retired member is
    /// never removed or repointed: a stored preference or a <c>KE_GRAPHICS_BACKEND</c> token naming one is
    /// redirected with a warning, and naming one in code throws <see cref="GpuBackendRetiredException"/>. An
    /// append has to pass the audit in <c>GpuBackendKindAppendAuditTests</c> and its Vulkan and Metal siblings.
    /// </remarks>
    public enum GpuBackendKind
    {
        /// <summary>
        /// RETIRED IN 18.0.0. Apple Metal through Veldrid: the macOS default until 17.40.0 and the one-release
        /// opt-out after it. Redirects to <see cref="MetalNative"/> from a stored preference or a
        /// <c>KE_GRAPHICS_BACKEND=metal</c> token, and throws <see cref="GpuBackendRetiredException"/> when
        /// named in code. See the remarks above.
        /// </summary>
        Metal = 0,
        /// <summary>
        /// RETIRED IN 18.0.0. Vulkan through Veldrid: the Linux (and catch-all) default until 17.40.0 and the
        /// one-release opt-out after it. Redirects to <see cref="VulkanNative"/>. See the remarks above.
        /// </summary>
        Vulkan = 1,
        /// <summary>Retired in 18.0.0: Direct3D 11 through Veldrid. It redirects to the platform default.</summary>
        Direct3D11 = 2,
        /// <summary>
        /// RETIRED IN 18.0.0. OpenGL through Veldrid, and the one retirement with NO native replacement: the
        /// engine never had an OpenGL implementation of its own and is not gaining one, so it redirects to
        /// whatever <see cref="GpuBackendSelector.ProbeOS"/> answers for the platform. It was never offered by
        /// <see cref="GpuBackendSelector.SupportedBackends"/> either, because there is no windowed GL path.
        /// See the remarks above.
        /// </summary>
        OpenGL = 3,

        /// <summary>Retired in 25.0.0: the engine's own Direct3D 11 backend. It redirects to the platform default.</summary>
        Direct3D11Native = 4,

        /// <summary>Vulkan through <c>KhaozEngine.Gpu.Vulkan</c>, the default on every system except macOS and selectable by <c>KE_GRAPHICS_BACKEND=vulkan-native</c>.</summary>
        VulkanNative = 5,

        /// <summary>Metal through <c>KhaozEngine.Gpu.Metal</c>, the default on macOS and selectable by <c>KE_GRAPHICS_BACKEND=metal-native</c>.</summary>
        MetalNative = 6,
    }

    /// <summary>
    /// Predicates over <see cref="GpuBackendKind"/> that more than one site needs, one per API that has two
    /// implementations. They live here rather than being spelled out at each site so the answer cannot drift:
    /// <see cref="IsDirect3D11"/> in particular is read by the driver-threading probe and by the log line that
    /// reports what the probe found, and a copy that disagreed would produce a session log claiming an answer
    /// nobody asked for.
    /// </summary>
    public static class GpuBackendKinds
    {
        /// <summary>
        /// Whether <paramref name="kind"/> is Direct3D 11 through EITHER implementation. This is the right question
        /// for anything that talks to the D3D11 API or reports on the D3D11 driver (the
        /// <c>D3D11_FEATURE_DATA_THREADING</c> probe and its log line), because the driver underneath is the same
        /// one whichever implementation drove it. It is the WRONG question for anything that creates a device,
        /// since both members are retired and no longer map onto an implementation.
        /// </summary>
        public static bool IsDirect3D11(this GpuBackendKind kind)
            => kind is GpuBackendKind.Direct3D11 or GpuBackendKind.Direct3D11Native;

        /// <summary>
        /// Whether <paramref name="kind"/> is Vulkan through EITHER implementation. The sibling of
        /// <see cref="IsDirect3D11"/> and it exists for the same reason (decision V-I5 of
        /// <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c>): the question gets asked at more than
        /// one site, and a copy of it spelled out at each site drifts.
        /// <para>
        /// It is the right question for anything that talks to the Vulkan API or reports on the Vulkan driver,
        /// because the driver and the ICD underneath are the same ones whichever implementation drove them. It is
        /// the WRONG question for anything that creates a device, since <see cref="GpuBackendKind.Vulkan"/> is
        /// retired and no longer maps onto an implementation. Nothing in the engine gates on it today, unlike
        /// <see cref="IsDirect3D11"/>, whose two readers are the driver-threading probe and the log line that
        /// reports what the probe found: Vulkan has no <c>D3D11_FEATURE_DATA_THREADING</c> analogue to ask about,
        /// so those two sites correctly exclude both Vulkan implementations.
        /// </para>
        /// </summary>
        public static bool IsVulkan(this GpuBackendKind kind)
            => kind is GpuBackendKind.Vulkan or GpuBackendKind.VulkanNative;

        /// <summary>
        /// Whether <paramref name="kind"/> is Apple Metal through EITHER implementation. The third of these
        /// predicates (decision M-I5 of <c>docs/design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md</c>).
        /// <para>
        /// It is the right question for anything that talks to the Metal API or reasons about how a Metal frame
        /// reaches the display, because the drawable and the display underneath are the same ones whichever
        /// implementation drove them. It is the WRONG question for anything that creates a device, since
        /// <see cref="GpuBackendKind.Metal"/> is retired and no longer maps onto an implementation.
        /// </para>
        /// <para>
        /// It has NO reader in the engine today, and the reason is worth recording rather than looking like an
        /// oversight. It was written for the software frame-cap pair in <c>KhaozEngine.Windowing</c>,
        /// <c>FrameCap.Resolve</c> and <c>DisplaySettings.RequiresFrameCapWarning</c>, which took the family arm
        /// as a CONSERVATIVE DEFAULT while which arm <see cref="GpuBackendKind.MetalNative"/> belongs in was an
        /// open measurement (decision M-W3). Rollout gate 5 took that measurement on 2026-08-11: the native
        /// present throttles the CPU from vsync alone, so both sites went back to an equality against
        /// <see cref="GpuBackendKind.Metal"/> and the software cap was the incumbent's alone. That incumbent was
        /// deleted in 18.0.0, so no live backend takes the cap. The predicate stays because the QUESTION it asks
        /// is still the right one for the next site that reasons about the Metal API rather than about one
        /// particular implementation of it.
        /// </para>
        /// </summary>
        public static bool IsMetal(this GpuBackendKind kind)
            => kind is GpuBackendKind.Metal or GpuBackendKind.MetalNative;
    }

    /// <summary>
    /// OS family used by <see cref="GpuBackendSelector"/>'s default probe. A tiny engine enum (rather than
    /// touching <c>RuntimeInformation</c> directly) so the selection logic is headless-testable: a test can
    /// drive <see cref="GpuBackendSelector.Select(string?, OSPlatformKind)"/> with any OS without mocking the
    /// real environment.
    /// </summary>
    public enum OSPlatformKind
    {
        /// <summary>An OS the probe does not specially recognize (falls back to the default backend).</summary>
        Unknown,
        /// <summary>macOS / OSX.</summary>
        MacOS,
        /// <summary>Windows.</summary>
        Windows,
        /// <summary>Linux.</summary>
        Linux,
    }
}
