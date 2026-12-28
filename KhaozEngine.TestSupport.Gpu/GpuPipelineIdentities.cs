using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using Xunit;
using static KhaozEngine.Tests.Gpu.GpuPipelineProperty;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The one property in which a pipeline differs from the base pipeline.</summary>
public enum GpuPipelineProperty
{
    VertexCode, FragmentCode, PreciseVertex,
    LayoutName, LayoutKind, LayoutStages, LayoutDynamic, SecondLayoutElement, SecondLayoutSet,
    Topology, Cull, Fill, FrontFace, DepthClip, Scissor, DepthTest, DepthWrite, DepthComparison,
    BlendEnabled, BlendSourceColor, BlendDestinationColor, BlendColorFunction,
    BlendSourceAlpha, BlendDestinationAlpha, BlendAlphaFunction, SecondBlend,
    BlendConstantRed, BlendConstantGreen, BlendConstantBlue, BlendConstantAlpha,
    VertexStride, VertexStep, VertexStepRate, VertexFormat, SecondVertexElement, SecondVertexStream,
    ColorFormat, SecondColorFormat, DepthFormat, SampleCount,
}

/// <summary>The construction identity that a device gives to graphics pipelines that differ in one property.</summary>
internal static class GpuPipelineIdentities
{
    /// <summary>The digest follows the changed property, except an ignored one, and is the same for the same description.</summary>
    internal static void AssertFollows(IGpuDevice device, GpuPipelineProperty changed, GpuPipelineProperty? ignored = null)
    {
        // A step rate counts only for a stream that steps per instance.
        var original = Read(device, changed == VertexStepRate ? VertexStep : null);
        var other = Read(device, changed);
        var again = Read(device, changed);
        bool layout = changed is LayoutName or LayoutKind or LayoutStages or LayoutDynamic or SecondLayoutElement or SecondLayoutSet;
        Assert.Equal((GpuDiagnosticStatus.Available, GpuDiagnosticStatus.Available), (original.PipelineSha256.Status, original.LayoutSha256.Status));
        Assert.Equal(changed == ignored, original.PipelineSha256 == other.PipelineSha256);
        Assert.Equal(!layout, original.LayoutSha256 == other.LayoutSha256);
        Assert.Equal((other.PipelineSha256, other.LayoutSha256), (again.PipelineSha256, again.LayoutSha256));
    }

    internal static GpuPipelineConstructionIdentity Read(IGpuDevice device, GpuPipelineProperty? changed = null)
    {
        T Pick<T>(GpuPipelineProperty property, T original, T other) => changed == property ? other : original;
        var program = Program(changed);
        using var shaders = device.Factory.CreateShaders(program);
        using var first = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement(Pick(LayoutName, "Src", "Source"), GpuResourceKind.TextureReadOnly,
                Pick(LayoutStages, GpuShaderStages.Fragment, GpuShaderStages.Vertex | GpuShaderStages.Fragment)),
            new GpuResourceLayoutElement(Pick(SecondLayoutElement, "Samp", "Sampler"), GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Params", program.Bindings[2].Kind, GpuShaderStages.Fragment, dynamic: changed == LayoutDynamic)));
        using var second = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement(Pick(SecondLayoutSet, "Extra", "Other"), GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
        var outputs = new GpuOutputDescription(Pick(DepthFormat, GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R32Float),
            Pick(ColorFormat, GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R16G16B16A16Float),
            Pick(SecondColorFormat, GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R16G16B16A16Float));
        using var pipeline = device.Factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            ResourceLayouts = [first, second],
            Topology = Pick(GpuPipelineProperty.Topology, GpuPrimitiveTopology.TriangleList, GpuPrimitiveTopology.LineList),
            Rasterizer = new(Pick(Cull, GpuFaceCull.None, GpuFaceCull.Back), Pick(Fill, GpuPolygonFill.Solid, GpuPolygonFill.Wireframe),
                Pick(FrontFace, GpuFrontFace.Clockwise, GpuFrontFace.CounterClockwise),
                depthClipEnabled: changed != DepthClip, scissorTestEnabled: changed != Scissor),
            DepthStencil = new(changed != DepthTest, changed != DepthWrite, Pick(DepthComparison, GpuComparison.LessEqual, GpuComparison.Less)),
            BlendAttachments =
            [
                new(changed != BlendEnabled,
                    Pick(BlendSourceColor, GpuBlendFactor.SourceAlpha, GpuBlendFactor.One),
                    Pick(BlendDestinationColor, GpuBlendFactor.InverseSourceAlpha, GpuBlendFactor.One),
                    Pick(BlendColorFunction, GpuBlendFunction.Add, GpuBlendFunction.Subtract),
                    Pick(BlendSourceAlpha, GpuBlendFactor.SourceAlpha, GpuBlendFactor.One),
                    Pick(BlendDestinationAlpha, GpuBlendFactor.InverseSourceAlpha, GpuBlendFactor.One),
                    Pick(BlendAlphaFunction, GpuBlendFunction.Add, GpuBlendFunction.Subtract)),
                Pick(SecondBlend, GpuBlendAttachment.AlphaBlend, GpuBlendAttachment.Additive),
            ],
            BlendFactor = new(Pick(BlendConstantRed, 0f, 1f), Pick(BlendConstantGreen, 0f, 1f),
                Pick(BlendConstantBlue, 0f, 1f), Pick(BlendConstantAlpha, 0f, 1f)),
            VertexLayouts =
            [
                new(stride: Pick(VertexStride, 32u, 48u), instanceStepRate: changed switch { VertexStep => 1u, VertexStepRate => 2u, _ => 0u },
                    [new("Position", GpuVertexElementFormat.Float3),
                        new("Uv", Pick(SecondVertexElement, GpuVertexElementFormat.Float2, GpuVertexElementFormat.Float3))]),
                new(stride: Pick(SecondVertexStream, 32u, 48u), instanceStepRate: 0,
                    [new("Color", Pick(VertexFormat, GpuVertexElementFormat.Float4, GpuVertexElementFormat.Float3))]),
            ],
            Outputs = outputs.WithSampleCount(Pick(SampleCount, 1, 4)),
        });
        return Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
    }

    /// <summary>The scaled copy with two more buffers, which it declares and does not read.</summary>
    internal static GpuShaderProgram Program(GpuPipelineProperty? changed = null)
    {
        var copy = GpuShaderBundle.FromAssembly(typeof(GpuShaderProgram).Assembly).Get("scaledCopy");
        var kind = changed == LayoutKind ? GpuResourceKind.StructuredBufferReadOnly : GpuResourceKind.UniformBuffer;
        return new(copy.Id, copy.Variant, vertexPreciseMath: changed == PreciseVertex,
            changed == VertexCode ? Rebuilt(copy.Vertex) : copy.Vertex,
            changed == FragmentCode ? Rebuilt(copy.Fragment) : copy.Fragment,
            [.. copy.Bindings, new("Params", 0, 2, kind, MetalIndex: 0, HlslRegister: 0),
                new("Extra", 1, 0, GpuResourceKind.UniformBuffer, MetalIndex: 1, HlslRegister: 1)]);
    }

    // The generator word of a SPIR-V header and a newline after the MSL change the bytes and nothing that a driver reads.
    static GpuShaderStageCode Rebuilt(GpuShaderStageCode code)
    {
        const int generator = 8;
        byte[] spirv = code.Spirv.ToArray();
        spirv[generator] ^= 1;
        return new(code.EntryPoint, spirv, code.Msl + "\n", code.Hlsl);
    }

    internal static GpuDiagnosticDigest Bytes(ReadOnlySpan<byte> bytes, string source)
        => new(Convert.ToHexStringLower(SHA256.HashData(bytes)), source, GpuDiagnosticStatus.Available, null);

    /// <summary>One digest over the source or the artifact of every stage.</summary>
    internal static GpuDiagnosticDigest StageSet(string field, params (string Stage, string EntryPoint, GpuDiagnosticDigest Digest)[] stages)
        => Fields("khaozengine.pipeline-stage-set/1", [field, stages.Length,
            .. stages.SelectMany(stage => (object[])[stage.Stage, stage.EntryPoint, Convert.FromHexString(stage.Digest.Sha256!)])]);

    /// <summary>One digest over the options that decide the generated code.</summary>
    internal static GpuDiagnosticDigest CodeGeneration(GpuBackendKind backend, params (string Key, string Value)[] options)
        => Fields("khaozengine.pipeline-code-generation/1", [(int)backend, options.Length,
            .. options.SelectMany(option => (object[])[option.Key, option.Value])]);

    static GpuDiagnosticDigest Fields(string domain, object[] fields)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        foreach (object field in fields.Prepend(domain))
        {
            byte[] raw = field switch
            {
                int number => BitConverter.GetBytes(number),
                string text => [.. BitConverter.GetBytes(Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)],
                _ => (byte[])field,
            };
            writer.Write(raw);
        }
        writer.Flush();
        return Bytes(bytes.ToArray(), domain);
    }
}
