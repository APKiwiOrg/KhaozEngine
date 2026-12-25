using System;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;

namespace KhaozEngine.Gpu.Metal
{
    /// <summary>Registers the engine's Metal backend, the default on macOS, and answers whether this system can run it.</summary>
    public static class KhaozEngineMetal
    {
        /// <summary>
        /// Whether this operating system can run the native Metal backend at all. False everywhere except macOS,
        /// and false is not a fault: it is the same "nothing to ask" answer the Direct3D 11 package's guard gives
        /// off Windows.
        /// <para>
        /// This is the platform GUARD the whole package hangs off. Marked
        /// <see cref="SupportedOSPlatformGuardAttribute"/> so the platform-compatibility analyzer treats a false
        /// return as ruling macOS out, which is what lets the Objective-C bodies keep their
        /// <c>[SupportedOSPlatform("macos")]</c> contract with ONE check rather than a drift-prone copy at every
        /// call site.
        /// </para>
        /// <para>
        /// It answers a question about the OPERATING SYSTEM and nothing else. Whether this machine has a Metal
        /// device the backend can actually use is the separate question the functional probe behind
        /// <see cref="GpuBackendSelector.IsBackendSupported"/> answers, and keeping the two apart is what stops a
        /// missing registration reading as an incapable machine.
        /// </para>
        /// </summary>
        [SupportedOSPlatformGuard("macos")]
        public static bool IsPlatformSupported => OperatingSystem.IsMacOS();

        /// <summary>
        /// The <see cref="GpuBackendKind"/> this backend registers under, PINNED TO ITS ORDINAL because the
        /// named member does not exist yet.
        /// <para>
        /// Row 3 (https://github.com/APKiwiOrg/KhaozEngine/issues/569) appends
        /// <c>GpuBackendKind.MetalNative = 6</c> with that explicit ordinal (decision M-I1), and its issue says
        /// it PARALLELISES with row 2 rather than preceding it, so this row may not depend on it. It may not do
        /// its work either: appending the member without row 3's <c>GoldenBackendToken</c> mapping would leave a
        /// kind that throws out of the golden filename path, which is precisely the silent-orphan failure that
        /// row's audit test exists to prevent, and row 3 additionally has two frame-cap sites and a
        /// frame-capture gate that degrade SILENTLY.
        /// </para>
        /// <para>
        /// So the value is written as the ordinal the design pins, and the registry keys by VALUE, which makes
        /// registration correct TODAY rather than deferred: the provider is really registered, the probe really
        /// answers through <see cref="GpuBackendSelector.IsBackendSupported"/>, and the test-side seat really
        /// registers something. The alternative considered and rejected was a <see cref="Register"/> that throws
        /// until row 3 lands, which would be a public method that lies about what the package does and a
        /// registration seat with nothing to register. This is the phase-3 precedent applied unchanged: its row
        /// 2 registered under <c>(GpuBackendKind)5</c> for exactly these reasons.
        /// </para>
        /// <para>
        /// Until row 3 landed this was a pinned <c>(GpuBackendKind)6</c> cast with a tripwire test forcing its
        /// replacement the moment the member existed. The tripwire fired at the rows' merge and both edits it
        /// prescribed were made: the cast is the named member now, and the constant stays only as the single
        /// spelling the provider and the test seat share.
        /// </para>
        /// </summary>
        internal const GpuBackendKind MetalNativeKind = GpuBackendKind.MetalNative;

        static readonly CppMetalProvider _provider = new();

        /// <summary>Makes <see cref="GpuBackendKind.MetalNative"/> creatable. It is safe on every system, loads nothing native, and a repeated call registers the same provider.</summary>
        public static void Register() => GpuBackendProviders.Register(MetalNativeKind, _provider);

        /// <summary>Creates the Objective-C bindings provider that the comparison suites and probes measure the C++ one against.</summary>
        internal static IGpuBackendProvider CreateControl() => new MetalBackendProvider();
    }
}
