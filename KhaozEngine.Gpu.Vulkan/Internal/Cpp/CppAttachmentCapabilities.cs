using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static class CppAttachmentCapabilities
{
    internal static IReadOnlyDictionary<GpuPixelFormat, IReadOnlyList<GpuTextureUsage>> Read(in khaoz_gpu_device_info info)
    {
        Dictionary<GpuPixelFormat, IReadOnlyList<GpuTextureUsage>> result = new();
        foreach (var format in Enum.GetValues<GpuPixelFormat>())
        {
            if ((uint)format >= 32) continue;
            uint bit = 1u << (int)format;
            List<GpuTextureUsage> usages = new(4);
            AddUsage(usages, info.color_attachment_formats, bit, GpuTextureUsage.RenderTarget);
            AddUsage(usages, info.sampled_color_attachment_formats, bit, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
            AddUsage(usages, info.depth_attachment_formats, bit, GpuTextureUsage.DepthStencil);
            AddUsage(usages, info.sampled_depth_attachment_formats, bit, GpuTextureUsage.DepthStencil | GpuTextureUsage.Sampled);
            if (usages.Count != 0) result.Add(format, usages.AsReadOnly());
        }
        return new ReadOnlyDictionary<GpuPixelFormat, IReadOnlyList<GpuTextureUsage>>(result);
    }

    static void AddUsage(List<GpuTextureUsage> usages, uint mask, uint bit, GpuTextureUsage usage)
    {
        if ((mask & bit) != 0) usages.Add(usage);
    }
}
