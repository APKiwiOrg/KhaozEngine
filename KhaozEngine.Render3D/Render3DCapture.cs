using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D
{
    /// <summary>A headless RGBA8 capture with information about the frame that produced it.</summary>
    public readonly record struct Render3DCapture(
        byte[] Rgba,
        int Width,
        int Height,
        GpuBackendKind Backend)
    {
        /// <summary>The scene renderer that recorded the captured frame.</summary>
        internal RendererKind? Renderer { get; init; }

        /// <summary>Scene GPU execution time in milliseconds when requested and available.</summary>
        public double? GpuTimeMs { get; init; }
    }
}
