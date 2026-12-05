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
    const string UnshippedVariant = "trace-unshipped";

    static GpuShaderBundle Render3DBundle => GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D"));

    [Theory]
    [InlineData(null, GpuBackendKind.MetalNative)]
    [InlineData("vulkan-native", GpuBackendKind.VulkanNative)]
    public void Scene_trace_accepts_the_os_default_and_explicit_backend(string? envOverride, GpuBackendKind backend)
    {
        var selection = GpuBackendSelector.Resolve(envOverride, OSPlatformKind.MacOS, userPreference: null);
        var trace = new CompiledSceneShaderTrace(selection);
        var factory = FactoryWithoutDevice(backend);
        var program = Render3DBundle.Get("post.blit");

        trace.Run(() => Assert.Throws<BackendWorkStoppedException>(() => factory.CreateShaders(program)),
            beforeBackend: _ => throw new BackendWorkStoppedException());

        var request = Assert.Single(trace.Requests);
        Assert.Equal((backend, program.Id), (request.Backend, request.ProgramId));
    }

    [Fact]
    public void Scene_trace_reports_an_invalid_backend_override()
    {
        const string invalid = "vulcan";
        var selection = GpuBackendSelector.Resolve(invalid, OSPlatformKind.MacOS, userPreference: null);

        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => new CompiledSceneShaderTrace(selection));

        Assert.Equal(GpuBackendSelector.EnvVarName, refusal.ParamName);
        Assert.Equal(invalid, refusal.ActualValue);
    }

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

    [Fact]
    public void A_successful_bundled_factory_call_notifies_the_observer_once()
    {
        var fixture = new VulkanResourceFixture();
        var program = Render3DBundle.Get("post.blit");
        var trace = new CompiledSceneShaderTrace(GpuBackendKind.VulkanNative);

        trace.Run(() =>
        {
            using IGpuShaderSet shaders = fixture.Factory.CreateShaders(program);
        });

        Assert.Equal(program.Id, Assert.Single(trace.Requests).ProgramId);
    }

    [Fact]
    public void Bundled_graphics_request_rejects_a_substituted_stage_for_a_shipped_key()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        var bundle = Render3DBundle;
        var shipped = bundle.Get("post.blit");
        var fragment = bundle.Get("post.edge").Fragment;
        var substituted = new GpuShaderProgram(shipped.Id, shipped.Variant, shipped.VertexPreciseMath,
            shipped.Vertex, fragment, shipped.Bindings);

        var request = AssertBundledRefusal(backend, backend, CompiledSceneShaderRefusal.EmbeddedPayloadMismatch,
            factory => factory.CreateShaders(substituted));

        Assert.Equal((shipped.Id, shipped.Variant), (request.ProgramId, request.Variant));
        Assert.Equal(new[] { TargetStage(backend, GpuShaderStages.Vertex, shipped.Vertex),
            TargetStage(backend, GpuShaderStages.Fragment, fragment) }, request.Stages.ToArray());
    }

    [Fact]
    public void Bundled_compute_request_rejects_a_substituted_stage_for_a_shipped_key()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        var bundle = Render3DBundle;
        var shipped = bundle.GetCompute("ocean.row", "n32");
        var code = bundle.GetCompute("ocean.column", "n32").Compute;
        var substituted = new GpuComputeProgram(shipped.Id, shipped.Variant, code, shipped.Bindings,
            shipped.ThreadGroupSizeX, shipped.ThreadGroupSizeY, shipped.ThreadGroupSizeZ, shipped.PreciseMath);

        var request = AssertBundledRefusal(backend, backend, CompiledSceneShaderRefusal.EmbeddedPayloadMismatch,
            factory => factory.CreateComputeShader(substituted));

        Assert.Equal((shipped.Id, shipped.Variant), (request.ProgramId, request.Variant));
        Assert.Equal(TargetStage(backend, GpuShaderStages.Compute, code), Assert.Single(request.Stages));
    }

    [Fact]
    public void Bundled_graphics_request_rejects_an_unshipped_variant_with_an_authentic_payload()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        var shipped = Render3DBundle.Get("post.blit");
        var unshipped = new GpuShaderProgram(shipped.Id, UnshippedVariant, shipped.VertexPreciseMath,
            shipped.Vertex, shipped.Fragment, shipped.Bindings);

        var request = AssertBundledRefusal(backend, backend, CompiledSceneShaderRefusal.EmbeddedPayloadMismatch,
            factory => factory.CreateShaders(unshipped));

        Assert.Equal((shipped.Id, UnshippedVariant), (request.ProgramId, request.Variant));
        Assert.Equal(new[] { TargetStage(backend, GpuShaderStages.Vertex, shipped.Vertex),
            TargetStage(backend, GpuShaderStages.Fragment, shipped.Fragment) }, request.Stages.ToArray());
    }

    [Fact]
    public void Bundled_compute_request_rejects_an_unshipped_variant_with_an_authentic_payload()
    {
        const GpuBackendKind backend = GpuBackendKind.VulkanNative;
        var shipped = Render3DBundle.GetCompute("ocean.row", "n32");
        var unshipped = new GpuComputeProgram(shipped.Id, UnshippedVariant, shipped.Compute, shipped.Bindings,
            shipped.ThreadGroupSizeX, shipped.ThreadGroupSizeY, shipped.ThreadGroupSizeZ, shipped.PreciseMath);

        var request = AssertBundledRefusal(backend, backend, CompiledSceneShaderRefusal.EmbeddedPayloadMismatch,
            factory => factory.CreateComputeShader(unshipped));

        Assert.Equal((shipped.Id, UnshippedVariant), (request.ProgramId, request.Variant));
        Assert.Equal(TargetStage(backend, GpuShaderStages.Compute, shipped.Compute), Assert.Single(request.Stages));
    }

    [Fact]
    public void Authentic_bundled_request_is_refused_on_a_backend_other_than_the_pin()
    {
        const GpuBackendKind backend = GpuBackendKind.Direct3D11Native;
        var shipped = Render3DBundle.GetCompute("ocean.row", "n32");

        var request = AssertBundledRefusal(backend, GpuBackendKind.VulkanNative, CompiledSceneShaderRefusal.UnexpectedBackend,
            factory => factory.CreateComputeShader(shipped));

        Assert.Equal((shipped.Id, shipped.Variant), (request.ProgramId, request.Variant));
        Assert.Equal(TargetStage(backend, GpuShaderStages.Compute, shipped.Compute), Assert.Single(request.Stages));
    }

    [Fact]
    public void The_refusal_reason_enum_is_public() => Assert.True(typeof(CompiledSceneShaderRefusal).IsPublic);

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
        var shipped = Render3DBundle.Get("post.blit");
        var unshipped = new GpuShaderProgram(shipped.Id, UnshippedVariant, shipped.VertexPreciseMath,
            shipped.Vertex, shipped.Fragment, shipped.Bindings);
        var stages = new[] { TargetStage(backend, GpuShaderStages.Vertex, shipped.Vertex),
            TargetStage(backend, GpuShaderStages.Fragment, shipped.Fragment) };
        Action<GpuShaderRequest>? original = GpuShaderRequestObservation.Observer;
        GpuShaderRequest? afterScope = null;
        try
        {
            GpuShaderRequestObservation.Observer = request =>
            {
                afterScope = request;
                throw new BackendWorkStoppedException();
            };
            CompiledSceneShaderRefusalException? caught = null;
            var refusal = Assert.Throws<CompiledSceneShaderRefusalException>(() =>
                trace.Run(() => caught = Assert.Throws<CompiledSceneShaderRefusalException>(() => factory.CreateShaders(unshipped))));
            Assert.Same(caught, refusal);
            Assert.Equal(CompiledSceneShaderRefusal.EmbeddedPayloadMismatch, refusal.Reason);
            Assert.Equal((backend, shipped.Id, UnshippedVariant), (refusal.Request.Backend, refusal.Request.ProgramId, refusal.Request.Variant));
            Assert.Equal(stages, refusal.Request.Stages.ToArray());
            Assert.Equal(refusal.Request, Assert.Single(trace.Requests));

            Assert.Throws<BackendWorkStoppedException>(() => factory.CreateShaders(shipped));
            var restoredRequest = Assert.IsType<GpuShaderRequest>(afterScope);
            Assert.Equal((backend, shipped.Id, shipped.Variant), (restoredRequest.Backend, restoredRequest.ProgramId, restoredRequest.Variant));
            Assert.Equal(stages, restoredRequest.Stages.ToArray());
        }
        finally
        {
            GpuShaderRequestObservation.Observer = original;
        }
    }

    static GpuShaderRequestStage RawStage(GpuShaderStages stage, string text)
        => new(stage, "main", GpuDiagnosticIdentityEncoding.Text(text, "glsl.utf8/1"));

    static GpuShaderRequest AssertBundledRefusal(GpuBackendKind backend, GpuBackendKind pinnedBackend,
        CompiledSceneShaderRefusal reason, Action<IGpuResourceFactory> create)
    {
        var factory = FactoryWithoutDevice(backend);
        var trace = new CompiledSceneShaderTrace(pinnedBackend);
        var refusal = Assert.Throws<CompiledSceneShaderRefusalException>(() =>
            trace.Run(() => create(factory), beforeBackend: _ => throw new BackendWorkStoppedException()));

        var request = Assert.Single(trace.Requests);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(pinnedBackend, refusal.ExpectedBackend);
        Assert.Equal(request, refusal.Request);
        Assert.Equal(backend, request.Backend);
        Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
        Assert.Equal(default, request.Options);
        return request;
    }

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
