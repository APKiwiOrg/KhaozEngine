using System;
using System.Collections.Immutable;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Silk.NET.Vulkan;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed partial class RendererPerfConstructionFixture : IGpuDeviceDiagnosticConfiguration,
    IGpuResourceMemoryDiagnostics
{
    internal Action<string>? ColdAction;
    internal string ArtifactSalt = "";
    internal IVulkanPipelineExecutableApi? CompilerApi;
    internal GpuPipelineCompilerReadResult? LastRead;
    internal System.Collections.Generic.List<KhaozEngine.Tests.Gpu.Performance.GpuPerfTimestampTestPool> Pools => _inner.Pools;
    internal GpuBackendKind ActualBackend = GpuBackendKind.VulkanNative;
    internal GpuEffectiveDiagnosticConfiguration Configuration = Production;
    internal readonly FixtureMemory Memory = new();
    public GpuEffectiveDiagnosticConfiguration DiagnosticConfiguration
    { get { ColdAction?.Invoke("configuration"); return Configuration; } }
    public GpuDeviceCounters Counters { get { ColdAction?.Invoke("counters"); return default; } }
    public GpuResourceMemorySnapshot ReadMemorySnapshot()
    { ColdAction?.Invoke("memory"); return Memory.ReadMemorySnapshot(); }
    GpuPipelineCompilerReadResult ColdRead(GpuPipelineConstructionIdentity witness, GpuPipelineCompilerReadRequest request,
        Action<string> check, CancellationToken cancellation)
    {
        CompilerReads++;
        ColdAction?.Invoke("read");
        var identity = new VulkanPipelineIdentity(witness.PipelineSha256.Sha256!, witness.SourceSha256.Sha256!,
            witness.ShaderArtifactSha256.Sha256!, witness.LayoutSha256.Sha256!, witness.CompilerFlags,
            witness.LocalSizeX, witness.LocalSizeY, witness.LocalSizeZ)
        { Stages = witness.Stages, CodeGeneration = witness.CodeGenerationSha256 };
        return LastRead = new VulkanPipelineDiagnostics(true, Configuration.PipelineStatisticsSupported,
            Configuration.PipelineExecutableFeatureEnabled, CompilerApi, "injected native operations", effective: Configuration)
            .Read(1, (PipelineCreateFlags)Configuration.PipelineCaptureFlags, identity, request, check, cancellation, witness);
    }

    // Buffer payload accounting, enough for the report to carry a peak and a live count.
    internal sealed class FixtureMemory
    {
        ulong _buffers, _peak, _count;

        internal IDisposable TrackBuffer(in GpuBufferDescription d)
        {
            ulong bytes = d.SizeInBytes;
            _buffers += bytes; _count++; _peak = Math.Max(_peak, _buffers);
            return new Lease(() => { _buffers -= bytes; _count--; });
        }

        internal GpuResourceMemorySnapshot ReadMemorySnapshot() => new(Logical(_buffers), Logical(0), Logical(0),
            Missing(), Missing(), Logical(_peak), Logical(_count, "count"), Missing(), Missing(), Missing(), null);

        static GpuDiagnosticMetric Logical(ulong value, string unit = "bytes") => new(
            new(GpuDiagnosticValueType.UInt64, UInt64: value), unit, "fixture live buffers",
            GpuDiagnosticStatus.Available, null, GpuDiagnosticProvenance.LogicalPayload);

        static GpuDiagnosticMetric Missing() => new(null, "bytes", "fixture live buffers",
            GpuDiagnosticStatus.Unsupported, "The fixture does not count this.", GpuDiagnosticProvenance.Unknown);

        sealed class Lease(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }
}
