namespace KhaozEngine.Render3D.Internal
{
    /// <summary>Precision headers retained for the archived GLSL temporal reference programs.</summary>
    internal static partial class ShaderSources
    {
        // ---- The two headers, each right after #version ----
        internal const string TemporalControlFlowGlsl = "#extension GL_EXT_control_flow_attributes : require\n";

        internal const string TemporalFullPrecisionGlsl = TemporalControlFlowGlsl + @"#define afloat float
#define avec3 vec3
#define avec4 vec4
#define toAfloat(v) (v)
#define toAvec3(v) (v)
#define toAvec4(v) (v)
#define toFloat(v) (v)
#define toVec3(v) (v)
// Below every value the 3x3 gathers, and above it: the start of its range.
#define TemporalRangeLimit 1.0e30
";

        internal const string TemporalHalfPrecisionGlsl =
            TemporalControlFlowGlsl + "#extension GL_EXT_shader_explicit_arithmetic_types_float16 : require\n" + @"#define afloat float16_t
#define avec3 f16vec3
#define avec4 f16vec4
#define toAfloat(v) float16_t(v)
#define toAvec3(v) f16vec3(v)
#define toAvec4(v) f16vec4(v)
#define toFloat(v) float(v)
#define toVec3(v) vec3(v)
// The largest finite half float, which every value the 3x3 gathers lies within.
#define TemporalRangeLimit 65504.0
";

        // ---- The four programs at half precision ----
        public const string TemporalResolveHalfFrag = "#version 450\n" + TemporalHalfPrecisionGlsl
            + TemporalResolveCoreGlsl + TemporalResolveMainGlsl;

        public const string TemporalAccumulateHalfFrag = "#version 450\n" + TemporalHalfPrecisionGlsl
            + TemporalAccumulateBodyGlsl;

        public const string TemporalDebugHalfFrag = "#version 450\n" + TemporalHalfPrecisionGlsl
            + TemporalResolveCoreGlsl + TemporalDebugMainGlsl;

        public const string TemporalProbeHalfFrag = "#version 450\n" + TemporalHalfPrecisionGlsl
            + TemporalResolveCoreGlsl + TemporalProbeMainGlsl;

        /// <summary>The fused resolve at a precision.</summary>
        public static string TemporalResolveFragment(TemporalResolvePrecision precision) =>
            precision == TemporalResolvePrecision.Half ? TemporalResolveHalfFrag : TemporalResolveFrag;

        /// <summary>The split's second pass at a precision. Its first pass has one.</summary>
        public static string TemporalAccumulateFragment(TemporalResolvePrecision precision) =>
            precision == TemporalResolvePrecision.Half ? TemporalAccumulateHalfFrag : TemporalAccumulateFrag;

        /// <summary>The debug views at a precision.</summary>
        public static string TemporalDebugFragment(TemporalResolvePrecision precision) =>
            precision == TemporalResolvePrecision.Half ? TemporalDebugHalfFrag : TemporalDebugFrag;

        /// <summary>The count probe at a precision.</summary>
        public static string TemporalProbeFragment(TemporalResolvePrecision precision) =>
            precision == TemporalResolvePrecision.Half ? TemporalProbeHalfFrag : TemporalProbeFrag;
    }
}
