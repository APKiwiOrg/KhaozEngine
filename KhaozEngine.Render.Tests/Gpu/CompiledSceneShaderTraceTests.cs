using System;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class CompiledSceneShaderTraceTests
{
    const string VertexGlsl = "#version 450\nvoid main() { gl_Position = vec4(0.0); }";
    const string FragmentGlsl = "#version 450\nlayout(location=0) out vec4 color; void main() { color = vec4(1.0); }";
    const string ComputeGlsl = "#version 450\nlayout(local_size_x=1) in; void main() {}";

    static GpuShaderBundle Render3DBundle => GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D"));

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative, false)]
    [InlineData(GpuBackendKind.VulkanNative, true)]
    [InlineData(GpuBackendKind.Direct3D11Native, false)]
    [InlineData(GpuBackendKind.Direct3D11Native, true)]
    [InlineData(GpuBackendKind.MetalNative, false)]
    [InlineData(GpuBackendKind.MetalNative, true)]
    public void Bundled_request_records_the_embedded_target_payload_before_backend_work(GpuBackendKind backend, bool compute)
    {
        IGpuResourceFactory factory = FactoryWithoutDevice(backend);
        var bundle = Render3DBundle;
        var trace = new CompiledSceneShaderTrace(backend);
        var graphics = bundle.Get("post.blit");
        var computeProgram = bundle.GetCompute("ocean.row", "n32");
        Action create = compute
            ? () => factory.CreateComputeShader(computeProgram)
            : () => factory.CreateShaders(graphics);
        trace.Run(() => Assert.Throws<BackendWorkStoppedException>(create),
            beforeBackend: _ => throw new BackendWorkStoppedException());

        var request = Assert.Single(trace.Requests);
        Assert.Equal(backend, request.Backend);
        Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
        Assert.Equal(compute ? "ocean.row" : "post.blit", request.ProgramId);
        Assert.Equal(compute ? "n32" : "", request.Variant);
        GpuShaderRequestStage[] expected = compute
            ? [TargetStage(backend, GpuShaderStages.Compute, computeProgram.Compute)]
            : [TargetStage(backend, GpuShaderStages.Vertex, graphics.Vertex),
               TargetStage(backend, GpuShaderStages.Fragment, graphics.Fragment)];
        Assert.Equal(expected, request.Stages.ToArray());
        Assert.All(request.Stages, stage => Assert.Equal(GpuDiagnosticStatus.Available, stage.Payload.Status));
    }

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative, false, false)]
    [InlineData(GpuBackendKind.VulkanNative, false, true)]
    [InlineData(GpuBackendKind.VulkanNative, true, false)]
    [InlineData(GpuBackendKind.VulkanNative, true, true)]
    [InlineData(GpuBackendKind.Direct3D11Native, false, false)]
    [InlineData(GpuBackendKind.Direct3D11Native, false, true)]
    [InlineData(GpuBackendKind.Direct3D11Native, true, false)]
    [InlineData(GpuBackendKind.Direct3D11Native, true, true)]
    [InlineData(GpuBackendKind.MetalNative, false, false)]
    [InlineData(GpuBackendKind.MetalNative, false, true)]
    [InlineData(GpuBackendKind.MetalNative, true, false)]
    [InlineData(GpuBackendKind.MetalNative, true, true)]
    public void Legacy_request_is_refused_before_backend_work_even_if_the_caller_catches_it(
        GpuBackendKind backend, bool compute, bool explicitPolicy)
    {
        IGpuResourceFactory factory = FactoryWithoutDevice(backend);
        var trace = new CompiledSceneShaderTrace(backend);
        GpuShaderCompileOptions options = new(PreciseMath: explicitPolicy);
        Action create = (compute, explicitPolicy) switch
        {
            (true, true) => () => factory.CreateComputeShaderFromSpirv(ComputeGlsl, options),
            (true, false) => () => factory.CreateComputeShaderFromSpirv(ComputeGlsl),
            (false, true) => () => factory.CreateShadersFromSpirv(VertexGlsl, FragmentGlsl, options),
            (false, false) => () => factory.CreateShadersFromSpirv(VertexGlsl, FragmentGlsl),
        };

        var refusal = Assert.Throws<CompiledSceneShaderRefusalException>(() =>
            trace.Run(() => Assert.Throws<CompiledSceneShaderRefusalException>(create)));
        var request = Assert.Single(trace.Requests);
        Assert.Equal(CompiledSceneShaderRefusal.LegacyGlsl, refusal.Reason);
        Assert.Equal(request, refusal.Request);
        Assert.Equal(backend, request.Backend);
        Assert.Equal(GpuShaderRequestRoute.LegacyGlsl, request.Route);
        Assert.Null(request.ProgramId);
        Assert.Null(request.Variant);
        Assert.Equal(options, request.Options);
        if (compute)
            Assert.Equal(RawStage(GpuShaderStages.Compute, ComputeGlsl), Assert.Single(request.Stages));
        else
            Assert.Equal(new[] { RawStage(GpuShaderStages.Vertex, VertexGlsl), RawStage(GpuShaderStages.Fragment, FragmentGlsl) },
                request.Stages.ToArray());
    }

    [Fact]
    public void Guard_restores_the_previous_observer_when_the_request_is_refused()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        IGpuResourceFactory factory = FactoryWithoutDevice(backend);
        var trace = new CompiledSceneShaderTrace(backend);
        Action<GpuShaderRequest>? original = GpuShaderRequestObservation.Observer;
        GpuShaderRequest? afterScope = null;
        try
        {
            GpuShaderRequestObservation.Observer = request =>
            {
                afterScope = request;
                throw new BackendWorkStoppedException();
            };
            Assert.Throws<CompiledSceneShaderRefusalException>(() =>
                trace.Run(() => factory.CreateComputeShaderFromSpirv(ComputeGlsl)));
            Assert.Throws<BackendWorkStoppedException>(() => factory.CreateShadersFromSpirv(VertexGlsl, FragmentGlsl));
            Assert.Equal(GpuShaderStages.Vertex, afterScope?.Stages[0].Stage);
        }
        finally
        {
            GpuShaderRequestObservation.Observer = original;
        }
    }

    static GpuShaderRequestStage RawStage(GpuShaderStages stage, string text)
        => new(stage, "main", GpuDiagnosticIdentityEncoding.Text(text, "glsl.utf8/1"));

    static GpuShaderRequestStage TargetStage(GpuBackendKind backend, GpuShaderStages stage, GpuShaderStageCode code)
        => backend switch
        {
            GpuBackendKind.VulkanNative => new(stage, "main",
                GpuDiagnosticIdentityEncoding.Bytes(code.Spirv.Span, "khaozengine.bundle-spirv/1")),
            GpuBackendKind.Direct3D11Native => new(stage, code.EntryPoint,
                GpuDiagnosticIdentityEncoding.Text(code.Hlsl, "khaozengine.bundle-hlsl/1")),
            GpuBackendKind.MetalNative => new(stage, code.EntryPoint,
                GpuDiagnosticIdentityEncoding.Text(code.Msl, "khaozengine.bundle-msl/1")),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };

    static IGpuResourceFactory FactoryWithoutDevice(GpuBackendKind backend)
    {
        // Reaching backend work with an uninitialized factory fails before it can touch a native device.
        return (IGpuResourceFactory)RuntimeHelpers.GetUninitializedObject(backend switch
        {
            GpuBackendKind.VulkanNative => typeof(VulkanResourceFactory),
            GpuBackendKind.Direct3D11Native => typeof(D3D11ResourceFactory),
            GpuBackendKind.MetalNative => typeof(MetalResourceFactory),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        });
    }

    sealed class BackendWorkStoppedException : Exception;
}
