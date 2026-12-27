namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>The totals one Vulkan device reports, whichever backend counted them.</summary>
internal readonly record struct VulkanMemoryTotals(ulong Buffers, ulong Textures, ulong Staging, ulong Peak,
    ulong Committed, ulong Allocations, ulong Resources);

/// <summary>Turns the memory totals of one Vulkan device into its report.</summary>
internal sealed partial class VulkanMemoryDiagnostics
{
    internal static GpuResourceMemorySnapshot Report(VulkanMemoryTotals totals, bool invalid, bool unknown = false,
        bool unknownPeak = false)
    {
        GpuDiagnosticMetric Logical(ulong value, string source, string unit = "bytes") =>
            invalid ? Missing("Device disposed or lost.", unit, GpuDiagnosticStatus.Invalid)
                : unknown ? Missing("Some live allocation requests have no logical payload metadata.", unit)
                : Available(value, unit, source, GpuDiagnosticProvenance.LogicalPayload);
        return new(Logical(totals.Buffers, "Vulkan requested buffer payload, retained through native resource retirement"),
            Logical(totals.Textures, "Vulkan texel payload including mips, layers and samples, retained through native retirement"),
            Logical(totals.Staging, "Vulkan staging and ring capacity, overlaps buffer and staging-texture payload, do not add"),
            Missing("History is not identified by the resource API."),
            Missing("Scratch is not identified by the resource API."),
            unknownPeak ? Missing("Peak includes allocation requests without logical payload metadata.")
                : Logical(totals.Peak, "Vulkan peak buffer plus texture payload, excludes backing heaps"),
            invalid ? Missing("Device disposed or lost.", "count", GpuDiagnosticStatus.Invalid)
                : Available(totals.Resources, "count", "Vulkan live resource suballocations, including staging blocks",
                    GpuDiagnosticProvenance.LogicalPayload),
            invalid ? Missing("Device disposed or lost.", status: GpuDiagnosticStatus.Invalid)
                : Available(totals.Committed, "bytes", "vkAllocateMemory allocationSize, includes retained and retiring chunks, excludes driver-owned memory",
                    GpuDiagnosticProvenance.BackendAllocation),
            Missing("No native residency query is enabled. Committed allocation is not residency."),
            Missing("VK_EXT_memory_budget is not enabled. Heap size is not a memory budget."), null)
        {
            LiveAllocationCount = invalid ? Missing("Device disposed or lost.", "count", GpuDiagnosticStatus.Invalid)
                : Available(totals.Allocations, "count", "Live vkAllocateMemory results, includes retained and retiring chunks",
                    GpuDiagnosticProvenance.BackendAllocation),
        };
    }

    static GpuDiagnosticMetric Available(ulong value, string unit, string source, GpuDiagnosticProvenance provenance)
        => new(new(GpuDiagnosticValueType.UInt64, UInt64: value), unit, source, GpuDiagnosticStatus.Available, null, provenance);

    static GpuDiagnosticMetric Missing(string reason, string unit = "bytes", GpuDiagnosticStatus status = GpuDiagnosticStatus.Unsupported)
        => new(null, unit, "Vulkan memory diagnostics", status, reason, GpuDiagnosticProvenance.Unknown);
}
