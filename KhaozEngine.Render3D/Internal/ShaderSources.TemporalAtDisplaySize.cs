namespace KhaozEngine.Render3D.Internal
{
    /// <summary>Archived split accumulation sources for matching internal and display sizes.</summary>
    internal static partial class ShaderSources
    {
        /// <summary>The switch, right after the precision header.</summary>
        internal const string TemporalAtDisplaySizeGlsl = "#define TemporalAtDisplaySize\n";

        /// <summary>The split's second pass at the display's own size, at full precision.</summary>
        public const string TemporalAccumulateAtDisplaySizeFrag = "#version 450\n" + TemporalFullPrecisionGlsl
            + TemporalAtDisplaySizeGlsl + TemporalAccumulateBodyGlsl;

        /// <summary>The split's second pass at the display's own size, at half precision.</summary>
        public const string TemporalAccumulateAtDisplaySizeHalfFrag = "#version 450\n" + TemporalHalfPrecisionGlsl
            + TemporalAtDisplaySizeGlsl + TemporalAccumulateBodyGlsl;
    }
}
