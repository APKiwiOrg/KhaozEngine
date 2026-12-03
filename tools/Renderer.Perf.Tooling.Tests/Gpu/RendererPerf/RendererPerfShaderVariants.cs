using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>Cold source identity for programs composed after the initialized shader fields.</summary>
internal static class RendererPerfShaderVariants
{
    internal static void AddTo(SortedDictionary<string, string> sources)
    {
        foreach (var program in ShippedShaderPrograms.GraphicsPrograms())
        {
            sources.Add("shipped." + program.Name + ".vertex", program.VertexGlsl);
            foreach (var backend in new[] { GpuBackendKind.VulkanNative, GpuBackendKind.Direct3D11Native, GpuBackendKind.MetalNative })
            {
                sources.Add("shipped." + backend + "." + program.Name + ".fragment", program.FragmentGlsl);
            }
        }
    }
}
