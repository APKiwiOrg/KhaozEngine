namespace KhaozEngine.Render3D
{
    /// <summary>Water workload diagnostics from the last view that reported them.</summary>
    public readonly struct WaterFrameStats
    {
        /// <summary>Managed ocean FFT priming waits, one on a priming draw and zero otherwise. Always zero on native scenes.</summary>
        public int OceanStalls { get; }

        /// <summary>Managed ocean FFT priming wait time in CPU milliseconds. Always zero on native scenes.</summary>
        public double OceanStallMs { get; }

        /// <summary>Clipmap grids rebuilt and re-uploaded across all water planes in the last draw that reported them.</summary>
        public int ClipmapRebuilds { get; }

        internal WaterFrameStats(int oceanStalls, double oceanStallMs, int clipmapRebuilds)
        {
            OceanStalls = oceanStalls;
            OceanStallMs = oceanStallMs;
            ClipmapRebuilds = clipmapRebuilds;
        }
    }
}
