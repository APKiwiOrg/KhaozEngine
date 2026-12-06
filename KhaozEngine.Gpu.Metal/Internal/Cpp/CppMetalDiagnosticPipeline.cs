using System;
using System.Buffers;
using System.Collections.Immutable;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_diagnostic_read_kind;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal abstract unsafe class CppMetalDiagnosticPipeline(CppMetalDevice owner, ulong handle, string kind,
    CppMetalResource shader, MetalPipelineDiagnostics diagnostics, bool compute)
    : CppMetalResource(owner, handle, kind), IGpuPipelineDiagnostics, IGpuPipelineConstructionDiagnostics
{
    public GpuPipelineConstructionIdentity ConstructionIdentity => diagnostics.ConstructionIdentity;

    public GpuPipelineCompilerReport ReadCompilerReport()
    {
        ulong device = Owner.HandleOrZero, pipeline = HandleOrZero;
        if (device == 0 || pipeline == 0 || shader.IsDisposed) return diagnostics.Read(invalid: true);

        byte[] bytes = ArrayPool<byte>.Shared.Rent((int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES);
        try
        {
            var (status, result) = ReadNativeDiagnostic(device, pipeline, KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA,
                bytes.AsSpan(0, (int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES));
            if (status != 0 || Owner.HandleOrZero == 0 || HandleOrZero == 0 || shader.IsDisposed)
                return diagnostics.Read(invalid: true);
            if (result.status != (uint)GpuDiagnosticStatus.Available)
                return new(ConstructionIdentity, (GpuDiagnosticStatus)result.status,
                    ((GpuDiagnosticAvailabilityReason)result.reason).ToString(), []);
            using var snapshot = JsonDocument.Parse(bytes.AsMemory(0, checked((int)result.written_bytes)));
            var root = snapshot.RootElement;
            if (!root.TryGetProperty("schema", out var schema) || schema.GetString() != "khaoz.metal.hardware-metadata/1")
                return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, "The native Metal diagnostic schema is unsupported.", []);
            MetalCounterMetadata counters = ReadCounters(root);
            return diagnostics.Read(invalid: false, compute ? () => ReadLimits(root) : null, () => counters);
        }
        catch (JsonException)
        {
            return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, "The native Metal diagnostic snapshot was malformed.", []);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal string? ReadNativeCompilerFlagsForTests()
    {
        var bytes = new byte[32_768];
        var (status, result) = ReadNativeDiagnostic(Owner.RequireHandle(), RequireHandle(nameof(ReadNativeCompilerFlagsForTests)),
            KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY, bytes);
        if (status != 0 || result.status != (uint)GpuDiagnosticStatus.Available) return null;
        using var witness = JsonDocument.Parse(bytes.AsMemory(0, checked((int)result.written_bytes)));
        return witness.RootElement.GetProperty(nameof(GpuPipelineConstructionIdentity.CompilerFlags)).GetString();
    }

    static (int Status, khaoz_gpu_diagnostic_read_result Result) ReadNativeDiagnostic(ulong device, ulong pipeline,
        khaoz_gpu_diagnostic_read_kind readKind, Span<byte> bytes)
    {
        var result = new khaoz_gpu_diagnostic_read_result
        {
            size = (uint)sizeof(khaoz_gpu_diagnostic_read_result),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (byte* output = bytes)
        {
            var request = new khaoz_gpu_diagnostic_read_desc
            {
                size = (uint)sizeof(khaoz_gpu_diagnostic_read_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)readKind,
                bytes = output,
                byte_capacity = (uint)bytes.Length,
                max_executables = 2,
                max_statistics_per_executable = 256,
                max_total_statistics = 512,
                max_text_utf8_bytes = 256,
                max_compiler_flags_utf8_bytes = 16384,
                max_enumeration_attempts = 1,
            };
            int status = khaoz_gpu_pipeline_read_diagnostics(device, pipeline, &request, &result, null);
            return (status, result);
        }
    }

    static MetalComputeLimits ReadLimits(JsonElement root)
        => new(root.GetProperty("executionWidth").GetUInt64(), root.GetProperty("maximumThreads").GetUInt64());

    static MetalCounterMetadata ReadCounters(JsonElement root)
    {
        if (!root.TryGetProperty("timestampStatus", out var timestamp))
            return new([], [], GpuDiagnosticStatus.Unsupported, "Cold counter metadata was not enabled on this explicit instance.");
        var sets = ImmutableArray.CreateBuilder<MetalCounterSetMetadata>();
        foreach (var set in root.GetProperty("sets").EnumerateArray())
        {
            var names = ImmutableArray.CreateBuilder<string>();
            foreach (var name in set.GetProperty("counters").EnumerateArray())
                names.Add(name.GetString()!);
            sets.Add(new(set.GetProperty("name").GetString()!, names.ToImmutable()));
        }
        var points = ImmutableArray.CreateBuilder<uint>();
        foreach (var point in root.GetProperty("points").EnumerateArray()) points.Add(point.GetUInt32());
        var status = (GpuDiagnosticStatus)timestamp.GetUInt32();
        bool available = status == GpuDiagnosticStatus.Available;
        return new(sets.ToImmutable(), points.ToImmutable(),
            sets.Count == 0 ? GpuDiagnosticStatus.Unsupported : GpuDiagnosticStatus.Available,
            sets.Count == 0 ? "The device advertises no counter sets." : null)
        {
            TimestampCapability = new(available ? new(GpuDiagnosticValueType.Boolean, Boolean: true) : null,
                "boolean", "MTLDevice timestamp counter, stage/blit sampling boundary and successful sample-buffer probe, capability only",
                status, available ? null : "Metal did not expose a usable timestamp sample buffer.", GpuDiagnosticProvenance.HardwareLimit)
        };
    }
}
