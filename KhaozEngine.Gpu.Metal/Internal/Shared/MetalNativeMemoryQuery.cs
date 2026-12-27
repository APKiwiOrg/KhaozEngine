using System;

namespace KhaozEngine.Gpu.Metal.Internal;

internal interface IMetalDeviceMemoryNative
{
    bool HasAllocationQuery { get; }
    bool HasUnifiedQuery { get; }
    nuint CurrentAllocatedSize { get; }
    bool HasUnifiedMemory { get; }
}

/// <summary>Native snapshot interpretation, separate from selector dispatch and safe to exercise headlessly.</summary>
internal static class MetalNativeMemoryQuery
{
    internal static MetalNativeMemorySnapshot Read(IMetalDeviceMemoryNative native)
    {
        bool? unified = null;
        string provenance;
        try
        {
            if (native.HasUnifiedQuery) unified = native.HasUnifiedMemory;
            provenance = Provenance(unified);
        }
        catch (Exception e) { provenance = "unified-memory provenance query failed: " + e.Message; }
        string source = Source(provenance);
        GpuDiagnosticMetric allocation;
        try
        {
            allocation = native.HasAllocationQuery
                ? Allocated(native.CurrentAllocatedSize, source)
                : new(null, "bytes", source, GpuDiagnosticStatus.Unsupported,
                    "The device does not respond to currentAllocatedSize (macOS 10.13+).", GpuDiagnosticProvenance.Unknown);
        }
        catch (Exception e)
        {
            allocation = new(null, "bytes", source, e is NotSupportedException ? GpuDiagnosticStatus.Unsupported
                : GpuDiagnosticStatus.Invalid, e.Message, GpuDiagnosticProvenance.BackendAllocation);
        }
        return new(allocation, unified);
    }

    /// <summary>The snapshot for values the native library already read.</summary>
    internal static MetalNativeMemorySnapshot Report(ulong allocatedBytes, bool? unified)
        => new(Allocated(allocatedBytes, Source(Provenance(unified))), unified);

    static GpuDiagnosticMetric Allocated(ulong bytes, string source)
        => new(new(GpuDiagnosticValueType.UInt64, UInt64: bytes), "bytes", source,
            GpuDiagnosticStatus.Available, null, GpuDiagnosticProvenance.BackendAllocation);

    static string Provenance(bool? unified) => unified switch
    {
        true => "unified CPU/GPU memory",
        false => "non-unified device memory",
        null => "unified-memory provenance unavailable (hasUnifiedMemory selector absent)",
    };

    static string Source(string provenance)
        => "MTLDevice.currentAllocatedSize, all resources allocated by this device including internal/driver resources, "
            + provenance + ", not residency or dedicated VRAM capacity, not additive with logical payload";
}
