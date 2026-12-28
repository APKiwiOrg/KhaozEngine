using System;
using System.Globalization;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>What a Metal resource layout and a resource set refuse, whichever backend creates them.</summary>
internal static class MetalBindingPolicy
{
    /// <summary>Refuses an element without a Metal index space, or a dynamic offset outside the buffer space.</summary>
    internal static void Validate(in GpuResourceLayoutElement element, int binding)
    {
        string where = $"'{Describe(element)}' at binding {binding.ToString(CultureInfo.InvariantCulture)} "
            + "of a native Metal resource layout";

        MetalIndexSpace space = MetalIndexSpaces.For(element.Kind);

        // Wider than the seam: Metal can offset a buffer of any kind per draw, not only a uniform buffer.
        if (!element.Dynamic || space == MetalIndexSpace.Buffer) return;

        throw new GpuResourceLayoutException(GpuResourceLayoutRefusal.DynamicOffsetUnsupportedForKind,
            $"{where} declares a {element.Kind} with a per-draw dynamic offset. On Metal the per-draw offset "
            + "is applied with -setVertexBufferOffset:atIndex: or its stage sibling, which exists only in the "
            + "[[buffer(n)]] space, so a dynamic offset on a texture or a sampler element has nowhere to go "
            + "and would be silently dropped at every bind. Declare it on the buffer element the offset is "
            + "meant for.",
            nameof(element))
        {
            Backend = GpuBackendKind.MetalNative,
            ElementName = element.Name,
            Binding = binding,
            ResourceKind = element.Kind,
        };
    }

    /// <summary>Refuses a bind window that does not lie inside the buffer.</summary>
    internal static void RequireWindowInBuffer(uint rangeOffset, uint range, uint bufferSizeBytes,
        string where, string? elementName = null, int? binding = null)
    {
        if (range != 0 && rangeOffset <= bufferSizeBytes && range <= bufferSizeBytes - rangeOffset) return;

        throw new GpuResourceSetException(GpuResourceSetRefusal.BufferWindowOutsideResource,
            $"{where} binds {range.ToString(CultureInfo.InvariantCulture)} bytes at offset "
            + $"{rangeOffset.ToString(CultureInfo.InvariantCulture)} of a "
            + $"{bufferSizeBytes.ToString(CultureInfo.InvariantCulture)}-byte buffer. The window is resolved "
            + "once at creation and Metal's own setters carry no length at all, so nothing downstream would "
            + "report a window that does not exist: the shader would read whatever follows the buffer.",
            nameof(range))
        {
            ElementName = elementName,
            Binding = binding,
            RangeOffset = rangeOffset,
            RangeBytes = range,
            BufferBytes = bufferSizeBytes,
        };
    }

    /// <summary>Requires sampled or mip-generation usage for a read-only bind and storage usage for a read-write bind.</summary>
    internal static void RequireTextureUsage(GpuResourceKind kind, GpuTextureUsage usage, string where,
        string? elementName = null, int? binding = null)
    {
        bool write = kind == GpuResourceKind.TextureReadWrite;

        GpuTextureUsage needed = write
            ? GpuTextureUsage.Storage
            : GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps;

        if ((usage & needed) != 0) return;

        throw new GpuResourceSetException(GpuResourceSetRefusal.TextureUsageMissing,
            $"{where} declares a {kind} bound to a texture created with usage {usage}, which cannot be "
            + (write ? "written" : "read") + " by a shader. A Metal texture's usage bits are fixed at "
            + "creation from the declared seam usage and no view narrows or widens one here (M-M10), so this "
            + "is a texture that was not created for the job rather than something the bind could arrange. "
            + "Add GpuTextureUsage." + (write ? "Storage" : "Sampled") + " to its description.",
            nameof(usage))
        {
            ElementName = elementName,
            Binding = binding,
            ResourceKind = kind,
            ActualUsage = usage,
            RequiredUsage = needed,
        };
    }

    /// <summary>The refusal of a resource whose Metal namespace is not the one the shader expects.</summary>
    internal static MetalBindRecordsStateException IndexSpaceMismatch(uint set, int binding, GpuShaderStages stage,
        in MetalIndexTableEntry expected, MetalIndexSpace actual)
        => new(MetalBindRecordsRefusal.IndexSpaceMismatch,
            $"Metal set {set}, binding {binding}, uses the {actual.Word()} namespace. "
            + $"The {stage} shader expects {expected.Space.Word()} at argument {expected.Index}.")
        {
            Set = set,
            Binding = binding,
            Stage = stage,
            ExpectedSpace = expected.Space.Word(),
            ActualSpace = actual.Word(),
            ArgumentIndex = expected.Index,
        };

    static string Describe(in GpuResourceLayoutElement element)
        => string.IsNullOrEmpty(element.Name) ? "<unnamed>" : element.Name;
}
