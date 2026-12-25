using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The one property in which a pipeline differs from the base pipeline.</summary>
public enum GpuPipelineProperty
{
    Nothing, Layout, Topology, Cull, Fill, FrontFace, DepthClip, DepthTest, DepthWrite, DepthComparison, Blend, BlendConstant,
    VertexFormat, VertexStep, ColorFormat, DepthFormat, SampleCount,
}

/// <summary>The construction identity that a device gives to graphics pipelines of one program.</summary>
internal static class GpuPipelineIdentities
{
    internal static GpuShaderProgram Program { get; } = GpuShaderBundle.FromAssembly(typeof(GpuShaderProgram).Assembly).Get("scaledCopy");

    /// <summary>The digest follows the changed property, and the same description gives the same digest again.</summary>
    internal static void AssertFollows(IGpuDevice device, GpuPipelineProperty changed)
    {
        var original = Read(device);
        var other = Read(device, changed);
        var again = Read(device, changed);
        Assert.Equal((GpuDiagnosticStatus.Available, GpuDiagnosticStatus.Available), (original.PipelineSha256.Status, original.LayoutSha256.Status));
        Assert.NotEqual(original.PipelineSha256, other.PipelineSha256);
        Assert.Equal(changed != GpuPipelineProperty.Layout, original.LayoutSha256 == other.LayoutSha256);
        Assert.Equal((other.PipelineSha256, other.LayoutSha256), (again.PipelineSha256, again.LayoutSha256));
    }

    internal static GpuPipelineConstructionIdentity Read(IGpuDevice device, GpuPipelineProperty changed = GpuPipelineProperty.Nothing)
    {
        bool Is(GpuPipelineProperty property) => changed == property;
        using var shaders = device.Factory.CreateShaders(Program);
        using var layout = device.Factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Src", GpuResourceKind.TextureReadOnly,
                Is(GpuPipelineProperty.Layout) ? GpuShaderStages.Vertex | GpuShaderStages.Fragment : GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment)));
        var element = Is(GpuPipelineProperty.VertexFormat) ? GpuVertexElementFormat.Float4 : GpuVertexElementFormat.Float3;
        var outputs = new GpuOutputDescription(Is(GpuPipelineProperty.DepthFormat) ? GpuPixelFormat.R32Float : GpuPixelFormat.D32FloatS8UInt,
            Is(GpuPipelineProperty.ColorFormat) ? GpuPixelFormat.R16G16B16A16Float : GpuPixelFormat.R8G8B8A8UNorm);
        using var pipeline = device.Factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = shaders,
            ResourceLayouts = [layout],
            Topology = Is(GpuPipelineProperty.Topology) ? GpuPrimitiveTopology.LineList : GpuPrimitiveTopology.TriangleList,
            Rasterizer = new(Is(GpuPipelineProperty.Cull) ? GpuFaceCull.Back : GpuFaceCull.None,
                Is(GpuPipelineProperty.Fill) ? GpuPolygonFill.Wireframe : GpuPolygonFill.Solid,
                Is(GpuPipelineProperty.FrontFace) ? GpuFrontFace.CounterClockwise : GpuFrontFace.Clockwise,
                depthClipEnabled: !Is(GpuPipelineProperty.DepthClip), scissorTestEnabled: true),
            DepthStencil = new(!Is(GpuPipelineProperty.DepthTest), !Is(GpuPipelineProperty.DepthWrite),
                Is(GpuPipelineProperty.DepthComparison) ? GpuComparison.Less : GpuComparison.LessEqual),
            BlendAttachments = [Is(GpuPipelineProperty.Blend) ? GpuBlendAttachment.Additive : GpuBlendAttachment.AlphaBlend],
            BlendFactor = new(Is(GpuPipelineProperty.BlendConstant) ? 0.5f : 0),
            VertexLayouts = [new(stride: 16, instanceStepRate: Is(GpuPipelineProperty.VertexStep) ? 1u : 0, [new("Position", element)])],
            Outputs = outputs.WithSampleCount(Is(GpuPipelineProperty.SampleCount) ? 4 : 1),
        });
        return Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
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
