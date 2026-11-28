using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Direct3D 11 loads a bundled program and checks it against a pipeline's layouts device-free.</summary>
public sealed class D3D11CompiledProgramPipelineTests
{
    static readonly GpuResourceLayoutElement Tex = new("Tex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment);
    static readonly GpuResourceLayoutElement Samp = new("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment);
    static readonly GpuResourceLayoutElement Vp = new("Vp", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true);

    [Theory]
    [InlineData("matching")]
    [InlineData("sprite-precise")]
    [InlineData("swapped layout")]
    [InlineData("samp register")]
    public void A_compiled_program_is_checked_against_its_layouts_before_any_native_object(string shape)
    {
        var liveness = new DeviceLiveness();
        var native = new ShaderApi();
        var compiler = new D3D11ShaderCompiler(liveness, native, null, 0,
            new(false, D3D11RecordMode.Deferred, false, false), null!);
        GpuShaderProgram sprite = GpuShaderBundle.FromAssembly(typeof(D3D11CompiledProgramPipelineTests).Assembly)
            .Get(shape == "sprite-precise" ? "sprite-precise" : "sprite");
        GpuShaderProgram program = shape == "samp register"
            ? new GpuShaderProgram(sprite.Id, sprite.Variant, sprite.VertexPreciseMath, sprite.Vertex, sprite.Fragment,
                sprite.Bindings.Select(b => b.Name == "Samp" ? b with { HlslRegister = b.HlslRegister + 1 } : b))
            : sprite;
        using var shaders = (D3D11ShaderSet)compiler.CreateShaderSet(program);
        var description = Description(shaders,
            new D3D11ResourceLayout(shape == "swapped layout" ? new(Samp, Tex) : new(Tex, Samp)),
            new D3D11ResourceLayout(new(Vp)));
        var pipelines = new PipelineApi();

        if (shape is not ("matching" or "sprite-precise"))
        {
            var refusal = Assert.Throws<ShaderValidationException>(() => new D3D11GraphicsPipeline(liveness, description, pipelines));
            Assert.Equal(shape == "swapped layout" ? ShaderValidationRefusal.BundleLayoutMismatch : ShaderValidationRefusal.D3D11RegisterMismatch,
                refusal.Reason);
            Assert.Equal("sprite", refusal.Label);
            Assert.Equal(0, refusal.Set);
            Assert.Equal(shape == "swapped layout" ? 0 : 1, refusal.Binding);
            Assert.Empty(native.Created);
            Assert.Empty(pipelines.Created);
            return;
        }

        using var pipeline = new D3D11GraphicsPipeline(liveness, description, pipelines);
        GpuPipelineConstructionIdentity identity = pipeline.ConstructionIdentity;
        Assert.Equal(["vertexMain", "fragmentMain"], identity.Stages.Select(stage => stage.EntryPoint));
        GpuDiagnosticDigest[] digests =
        [
            identity.PipelineSha256, identity.SourceSha256, identity.ShaderArtifactSha256, identity.LayoutSha256,
            identity.DiagnosticConfigurationSha256, identity.CodeGenerationSha256,
            .. identity.Stages.SelectMany(stage => new[] { stage.SourceSha256, stage.ShaderArtifactSha256 }),
        ];
        Assert.All(digests, digest =>
        {
            Assert.Equal(GpuDiagnosticStatus.Available, digest.Status);
            Assert.Matches("^[0-9a-f]{64}$", digest.Sha256);
        });
        Assert.NotEqual(GpuDiagnosticStatus.Invalid, pipeline.ReadCompilerReport().Status);
        uint ieeeStrictness = (uint)Vortice.D3DCompiler.ShaderFlags.IeeeStrictness;
        Assert.Equal(shape == "sprite-precise", (Flags1(shaders.VertexEvidence!) & ieeeStrictness) != 0);
        Assert.Equal(0u, Flags1(shaders.PixelEvidence!) & ieeeStrictness);
    }

    static uint Flags1(D3D11ShaderEvidence evidence)
        => uint.Parse(evidence.CodeGenerationOptions.Single(option => option.Key == "d3d.flags1").Value,
            NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    static GpuPipelineDescription Description(IGpuShaderSet shaders, params IGpuResourceLayout[] layouts) => new()
    {
        BlendFactor = Vector4.Zero,
        BlendAttachments = [GpuBlendAttachment.OverrideBlend],
        DepthStencil = GpuDepthStencilState.Disabled,
        Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
        Topology = GpuPrimitiveTopology.TriangleList,
        ResourceLayouts = layouts,
        ShaderSet = shaders,
        VertexLayouts = new List<GpuVertexLayoutDescription>
        {
            new(new GpuVertexElement("LocalPos", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Uv", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
                new GpuVertexElement("Local", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Shape", GpuVertexElementFormat.Float4),
                new GpuVertexElement("Mode", GpuVertexElementFormat.Float2)),
        },
        Outputs = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
    };

    sealed class ShaderApi : ID3D11ShaderCompilerApi
    {
        internal List<D3D11ShaderStage> Created { get; } = [];
        public D3D11CompiledPair Pair(string vertex, string pixel, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledCompute Compute(string source, uint flags, D3D11DxbcCache? cache) => throw new InvalidOperationException();
        public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache) => new([1, 2, 3], [4, 5, 6]);
        public object CreateShader(byte[] dxbc, D3D11ShaderStage stage)
        {
            Created.Add(stage);
            throw new InvalidOperationException("No native shader exists in a device-free test.");
        }
    }

    sealed class PipelineApi : ID3D11GraphicsPipelineApi
    {
        internal List<GpuPipelineDescription> Created { get; } = [];
        public D3D11GraphicsPipelineObjects Create(in GpuPipelineDescription description, ID3D11ShaderSet shaders, D3D11InputElement[] elements)
        {
            Created.Add(description);
            throw new InvalidOperationException("No native pipeline exists in a device-free test.");
        }
    }
}
