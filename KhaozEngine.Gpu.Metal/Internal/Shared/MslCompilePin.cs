using System.Globalization;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>Native Metal library options for the bundled MSL language and arithmetic policy.</summary>
    internal static class MslCompilePin
    {
        /// <summary>Metal Shading Language 3.2, as <c>macos-26</c> reports it. Packed
        /// <c>(major &lt;&lt; 16) | minor</c>, which is how <c>MTLLanguageVersion</c> is defined.</summary>
        internal const uint LanguageVersion = (3u << 16) | 2u;

        /// <summary>The major half of <see cref="LanguageVersion"/>, for a message and for the identity.</summary>
        internal const uint LanguageVersionMajor = LanguageVersion >> 16;

        /// <summary>The minor half of <see cref="LanguageVersion"/>.</summary>
        internal const uint LanguageVersionMinor = LanguageVersion & 0xFFFFu;

        /// <summary>Fast math ON, which is the default the goldens were baked under.</summary>
        internal const bool FastMathEnabled = true;

        /// <summary>Precise compute and vertex stages disable fast math. Fragment policy stays at the pin.</summary>
        internal static bool FastMathEnabledFor(MetalShaderStage stage, GpuShaderCompileOptions options)
            => FastMathEnabled && !(options.PreciseMath && stage is MetalShaderStage.Vertex or MetalShaderStage.Compute);

        internal static string IdentityFor(MetalShaderStage stage, GpuShaderCompileOptions options)
            => IdentityFor(FastMathEnabledFor(stage, options));

        internal static string IdentityFor(bool fastMathEnabled)
            => fastMathEnabled == FastMathEnabled ? Identity : BuildIdentity(fastMathEnabled);

        /// <summary>Invariant position computation OFF, matching the incumbent.</summary>
        internal const bool PreserveInvariance = false;

        /// <summary>Stable identity for the Metal library compile options.</summary>
        internal static readonly string Identity = BuildIdentity(FastMathEnabled);

        static string BuildIdentity(bool fastMathEnabled)
            => "metal/compile"
            + ";languageVersion=" + LanguageVersionMajor.ToString(CultureInfo.InvariantCulture)
            + "." + LanguageVersionMinor.ToString(CultureInfo.InvariantCulture)
            + ";fastMath=" + Bit(fastMathEnabled)
            + ";preserveInvariance=" + Bit(PreserveInvariance);

        // 1 / 0 rather than true / false, matching the sibling pins: nothing but a hash reads this token.
        static string Bit(bool value) => value ? "1" : "0";
    }
}
