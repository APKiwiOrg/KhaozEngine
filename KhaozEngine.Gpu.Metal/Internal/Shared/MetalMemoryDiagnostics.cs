namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed record MetalNativeMemorySnapshot(GpuDiagnosticMetric AllocatedBytes, bool? UnifiedMemory);

/// <summary>The totals one Metal device reports, whichever backend counted them.</summary>
internal readonly record struct MetalMemoryTotals(ulong Buffers, ulong Textures, ulong Capacity, ulong Peak, ulong Resources);

/// <summary>Turns the memory totals of one Metal device into its report.</summary>
internal sealed partial class MetalMemoryDiagnostics
{
    const string Unreadable = "The device was disposed or lost, or its close has not finished.";

    internal static GpuResourceMemorySnapshot Report(MetalMemoryTotals totals, MetalNativeMemorySnapshot native,
        bool invalid, string capacitySource, string countSource)
    {
        GpuDiagnosticMetric Logical(ulong value, string source, string unit = "bytes") => invalid
            ? Missing(Unreadable, unit, GpuDiagnosticStatus.Invalid)
            : new(new(GpuDiagnosticValueType.UInt64, UInt64: value), unit, source,
                GpuDiagnosticStatus.Available, null, GpuDiagnosticProvenance.LogicalPayload);
        return new(Logical(totals.Buffers, "Metal live owned buffer requested payload, ring logical window only"),
            Logical(totals.Textures, "Metal live owned packed upload texel payload including mips, cube faces, layers and samples, excludes native padding"),
            Logical(totals.Capacity, capacitySource),
            Missing("History is not identified by the resource API."), Missing("Scratch is not identified by the resource API."),
            Logical(totals.Peak, "Metal peak live buffer plus packed texture payload, excludes native allocations and extra staging capacity"),
            Logical(totals.Resources, countSource, "count"),
            native.AllocatedBytes,
            Missing("Metal supplies no residency snapshot here. Device allocation and adapter capacity are not residency."),
            Missing("No hard native budget is exposed here. recommendedMaxWorkingSetSize is a performance recommendation, not a budget."),
            native.UnifiedMemory);
    }

    internal static MetalNativeMemorySnapshot InvalidNative()
        => new(Missing(Unreadable, status: GpuDiagnosticStatus.Invalid), null);

    internal static GpuDiagnosticMetric Missing(string reason, string unit = "bytes", GpuDiagnosticStatus status = GpuDiagnosticStatus.Unsupported)
        => new(null, unit, "Metal memory diagnostics", status, reason, GpuDiagnosticProvenance.Unknown);
}
