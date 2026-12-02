using System.Numerics;

namespace KhaozEngine.Gpu
{
    /// <summary>Adapts a GPU-bound view-projection to the backend's clip-space Y. CPU picking matrices stay raw.</summary>
    public static class GpuClip
    {
        /// <summary>Returns <paramref name="viewProj"/> unchanged when the backend's clip-space Y matches the
        /// authored (Metal/D3D) convention, or with clip-space Y negated when
        /// <see cref="GpuCapabilities.ClipSpaceYInverted"/> is set.</summary>
        public static Matrix4x4 Correct(Matrix4x4 viewProj, GpuCapabilities caps) =>
            caps.ClipSpaceYInverted ? viewProj * Matrix4x4.CreateScale(1f, -1f, 1f) : viewProj;
    }
}
