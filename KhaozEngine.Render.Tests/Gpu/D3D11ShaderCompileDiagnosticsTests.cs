using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("AllocSensitive")]
public sealed class D3D11ShaderCompileDiagnosticsTests
{
    const string Hlsl = "abc";
    const string HlslHash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disabled_DoesNotRecordOrAllocate(bool previouslyEnabled)
    {
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        if (previouslyEnabled) { using (diagnostics.Use()) { } }
        using (D3D11ShaderCompileDiagnostics.MeasureCompile("source", "program", D3D11ShaderStage.Fragment, Hlsl)) { }
        D3D11ShaderCompileDiagnostics.RecordCacheHit("source", "program", D3D11ShaderStage.Fragment);

        long allocated;
        using (AllocationRegion.Start("disabled D3D11 compile diagnostic"))
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            using (D3D11ShaderCompileDiagnostics.MeasureCompile("source", "program", D3D11ShaderStage.Fragment, Hlsl)) { }
            D3D11ShaderCompileDiagnostics.RecordCacheHit("source", "program", D3D11ShaderStage.Fragment);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Empty(diagnostics.GetRecords());
    }

    [Theory]
    [InlineData(nameof(D3D11ShaderStage.Vertex), GpuShaderStages.Vertex)]
    [InlineData(nameof(D3D11ShaderStage.Fragment), GpuShaderStages.Fragment)]
    [InlineData(nameof(D3D11ShaderStage.Compute), GpuShaderStages.Compute)]
    public void Enabled_RecordsEachCompileAndCacheHitOnce(string stage, GpuShaderStages expectedStage)
    {
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        var nativeStage = Enum.Parse<D3D11ShaderStage>(stage);
        using (diagnostics.Use())
        {
            using (D3D11ShaderCompileDiagnostics.MeasureCompile("source", "program", nativeStage, Hlsl)) { }
            D3D11ShaderCompileDiagnostics.RecordCacheHit("cached-source", "cached-program", nativeStage);
        }

        Assert.Collection(diagnostics.GetRecords(), compiled =>
        {
            Assert.Equal("source", compiled.SourceKey);
            Assert.Equal("program", compiled.Program);
            Assert.Equal(expectedStage, compiled.Stage);
            Assert.Equal(3, compiled.HlslByteLength);
            Assert.Equal(HlslHash, compiled.HlslSha256);
            Assert.False(compiled.CacheHit);
            Assert.True(compiled.Milliseconds >= 0);
        }, cached =>
        {
            Assert.Equal("cached-source", cached.SourceKey);
            Assert.Equal("cached-program", cached.Program);
            Assert.Equal(expectedStage, cached.Stage);
            Assert.Null(cached.HlslByteLength);
            Assert.Null(cached.HlslSha256);
            Assert.True(cached.CacheHit);
            Assert.Equal(0, cached.Milliseconds);
        });
    }

    [Fact]
    public void HlslLength_CountsUtf8Bytes()
    {
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        using (diagnostics.Use())
        using (D3D11ShaderCompileDiagnostics.MeasureCompile("source", "program", D3D11ShaderStage.Fragment, "//\u03bb")) { }
        Assert.Equal(4, Assert.Single(diagnostics.GetRecords()).HlslByteLength);
    }

    [Fact]
    public void NestedScopes_RestoreTheirParentAndStopRecordingAfterDisposal()
    {
        var outer = new D3D11ShaderCompileDiagnostics();
        var inner = new D3D11ShaderCompileDiagnostics();
        using (outer.Use())
        {
            using (inner.Use()) D3D11ShaderCompileDiagnostics.RecordCacheHit("inner", "program", D3D11ShaderStage.Vertex);
            D3D11ShaderCompileDiagnostics.RecordCacheHit("outer", "program", D3D11ShaderStage.Fragment);
        }
        D3D11ShaderCompileDiagnostics.RecordCacheHit("outside", "program", D3D11ShaderStage.Compute);
        Assert.Equal("inner", Assert.Single(inner.GetRecords()).SourceKey);
        Assert.Equal("outer", Assert.Single(outer.GetRecords()).SourceKey);
    }

    [Fact]
    public async Task EnabledScope_FlowsToACompileWorker()
    {
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        using (diagnostics.Use())
            await Task.Run(() => D3D11ShaderCompileDiagnostics.RecordCacheHit("worker", "program", D3D11ShaderStage.Compute));
        Assert.Equal("worker", Assert.Single(diagnostics.GetRecords()).SourceKey);
    }

    [Fact]
    public void FailedCompile_RecordsOnceAndPreservesTheException()
    {
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        var failure = new InvalidOperationException("compile failed");
        using (diagnostics.Use())
        {
            var actual = Assert.Throws<InvalidOperationException>((Action)(() =>
            {
                using var measurement = D3D11ShaderCompileDiagnostics.MeasureCompile("source", "program", D3D11ShaderStage.Fragment, Hlsl);
                throw failure;
            }));
            Assert.Same(failure, actual);
        }
        Assert.False(Assert.Single(diagnostics.GetRecords()).CacheHit);
    }

    [Fact]
    public void WindowsCompilePath_ReportsColdAndWarmStagesWithoutChangingDxbc()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(D3D11ShaderCompileDiagnosticsTests).Assembly);
        var graphics = bundle.Get("landing12Vulkan.graphics");
        var compute = bundle.GetCompute("landing12Compute.timestamp");
        if (!KhaozEngineD3D11.IsPlatformSupported) return;
        const uint flags = D3D11ShaderDebug.Optimized;
        string directory = Path.Combine(Path.GetTempPath(), "ke-d3d11-compile-diagnostics-" + Guid.NewGuid().ToString("N"));
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        try
        {
            var baselinePair = D3D11ShaderBuild.Program(graphics, flags, null);
            var baselineCompute = D3D11ShaderBuild.Compute(compute, flags, null);
            var cache = new D3D11DxbcCache(directory);
            using (diagnostics.Use())
            {
                var coldPair = D3D11ShaderBuild.Program(graphics, flags, cache);
                var coldCompute = D3D11ShaderBuild.Compute(compute, flags, cache);
                var warmPair = D3D11ShaderBuild.Program(graphics, flags, cache);
                var warmCompute = D3D11ShaderBuild.Compute(compute, flags, cache);
                Assert.Equal(baselinePair.VertexDxbc, coldPair.VertexDxbc);
                Assert.Equal(baselinePair.FragmentDxbc, coldPair.FragmentDxbc);
                Assert.Equal(baselineCompute.Dxbc, coldCompute.Dxbc);
                Assert.Equal(coldPair.VertexDxbc, warmPair.VertexDxbc);
                Assert.Equal(coldPair.FragmentDxbc, warmPair.FragmentDxbc);
                Assert.Equal(coldCompute.Dxbc, warmCompute.Dxbc);
            }
            var records = diagnostics.GetRecords();
            Assert.Equal(6, records.Length);
            AssertStage(records, GpuShaderStages.Vertex, graphics.Vertex);
            AssertStage(records, GpuShaderStages.Fragment, graphics.Fragment);
            AssertStage(records, GpuShaderStages.Compute, compute.Compute);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    static void AssertStage(D3D11ShaderCompileRecord[] records, GpuShaderStages stage, GpuShaderStageCode code)
    {
        var cold = Assert.Single(records, record => record.Stage == stage && !record.CacheHit);
        var warm = Assert.Single(records, record => record.Stage == stage && record.CacheHit);
        byte[] hlsl = Encoding.UTF8.GetBytes(code.Hlsl);
        Assert.Equal(hlsl.Length, cold.HlslByteLength);
        Assert.Equal(D3D11ShaderEvidence.Hash(hlsl), cold.HlslSha256);
        Assert.Equal(code.EntryPoint, cold.EntryPoint);
        Assert.Equal(cold.SourceKey, warm.SourceKey);
    }
}
