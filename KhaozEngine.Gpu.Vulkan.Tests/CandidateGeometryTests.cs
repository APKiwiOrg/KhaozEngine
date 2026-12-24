using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const uint VertexBytes = 32;
    const uint InstanceBytes = 16;
    const uint FirstInstance = 1;
    const int BaseVertex = -1;

    [NativeTheory]
    [InlineData(GpuIndexFormat.UInt16)]
    [InlineData(GpuIndexFormat.UInt32)]
    public void IndexedInstancesReadTheirVertexAndIndexWindows(GpuIndexFormat format)
    {
        using var device = Open();
        using var mesh = new IndexedDrawBuffers(device, format);
        using var pipeline = CreateGeometryPipeline(device.Factory);
        using var output = device.Factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = device.Factory.CreateFramebuffer(null, output);
        using var commands = device.Factory.CreateCommandList();

        // Neither the last recording nor a bind outside one leaves anything bound.
        for (int recording = 0; recording < 2; recording++)
        {
            mesh.BindVertices(commands);
            commands.Begin();
            commands.SetFramebuffer(frame);
            commands.ClearColorTarget(0, default);
            commands.SetPipeline(pipeline);
            mesh.BindVertices(commands);
            mesh.BindIndex(commands);
            mesh.Draw(commands);
            commands.End();
            device.Submit(commands);
        }

        AssertGeometryPixels(device, output);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData("index")]
    [InlineData("vertex")]
    public void IndexedDrawRefusesMissingGeometry(string missing)
    {
        using var device = Open();
        using var mesh = new IndexedDrawBuffers(device, GpuIndexFormat.UInt16);
        using var pipeline = CreateGeometryPipeline(device.Factory);
        using var output = device.Factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = device.Factory.CreateFramebuffer(null, output);
        using var commands = device.Factory.CreateCommandList();

        commands.Begin();
        commands.SetFramebuffer(frame);
        commands.SetPipeline(pipeline);
        commands.SetVertexBuffer(0, mesh.Vertices, VertexBytes);
        if (missing == "index")
            commands.SetVertexBuffer(1, mesh.Instances, InstanceBytes);
        else
            mesh.BindIndex(commands);

        var refusal = Assert.Throws<GpuRecordingStateException>(() => mesh.Draw(commands));
        Assert.Equal(missing == "index" ? GpuRecordingStateRefusal.IndexBufferNotBound
            : GpuRecordingStateRefusal.VertexBufferNotBound, refusal.Reason);
        Assert.Equal(nameof(IGpuCommandList.DrawIndexed), refusal.Command);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(missing == "index" ? null : 1u, refusal.Slot);

        mesh.BindVertices(commands);
        mesh.BindIndex(commands);
        mesh.Draw(commands);
        commands.End();
        device.Submit(commands);
        AssertGeometryPixels(device, output);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(GpuBufferUsage.VertexBuffer)]
    [InlineData(GpuBufferUsage.IndexBuffer)]
    public void BoundGeometryBuffersKeepTheMappedSubmitRefusal(GpuBufferUsage role)
    {
        using var device = Open();
        using var mesh = new IndexedDrawBuffers(device, GpuIndexFormat.UInt16, role);
        using var pipeline = CreateGeometryPipeline(device.Factory);
        using var output = device.Factory.CreateTexture(new(4, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var frame = device.Factory.CreateFramebuffer(null, output);
        using var first = device.Factory.CreateCommandList();
        using var second = device.Factory.CreateCommandList();
        IGpuCommandList[] lists = [first, second];
        var geometry = role == GpuBufferUsage.VertexBuffer ? mesh.Vertices : mesh.Indices;

        foreach (var commands in lists)
        {
            commands.Begin();
            commands.SetFramebuffer(frame);
            commands.SetPipeline(pipeline);
            mesh.BindVertices(commands);
            mesh.BindIndex(commands);
        }
        foreach (var commands in lists)
        {
            mesh.Draw(commands);
            commands.End();
        }

        device.Map(geometry, GpuMapMode.Write);
        try
        {
            foreach (var commands in lists)
                AssertUsedWhileMapped(device, GpuMapMode.Write, nameof(IGpuDevice.Submit), () => device.Submit(commands));
        }
        finally
        {
            device.Unmap(geometry);
        }

        foreach (var commands in lists) device.Submit(commands);
        AssertGeometryPixels(device, output);
        AssertValidated(device);
    }

    [NativeFact]
    public void CandidateVertexInputRefusesUnsupportedInstanceDivisors()
    {
        using var device = Open();
        var factory = device.Factory;
        using var shader = factory.CreateShaders(GeometryProgram());
        var desc = GeometryPipelineDescription(shader);
        desc.VertexLayouts[1] = new(InstanceBytes, 2, desc.VertexLayouts[1].Elements);

        var refusal = Assert.Throws<VulkanVertexInputException>(() => factory.CreateGraphicsPipeline(desc));
        Assert.Equal(VulkanVertexInputRefusal.InstanceDivisorUnsupported, refusal.Reason);
        Assert.Equal(2u, refusal.InstanceStepRate);
        Assert.Equal(1, refusal.Slot);
        Assert.Equal(1u, refusal.MaximumStepRate);
        Assert.Equal("stepRate", refusal.ParamName);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeometryDepthTestKeepsTheNearTriangle(bool nearFirst)
    {
        using var device = Open();
        var factory = device.Factory;
        var depthFormat = device.Capabilities.AttachmentUsages!
            .First(entry => entry.Value.Contains(GpuTextureUsage.DepthStencil)).Key;
        using var pipeline = CreateGeometryPipeline(factory, depthFormat);
        using var output = factory.CreateTexture(new(2, 2, DrawFormat, GpuTextureUsage.RenderTarget));
        using var depth = factory.CreateTexture(new(2, 2, depthFormat, GpuTextureUsage.DepthStencil));
        using var frame = factory.CreateFramebuffer(depth, output);
        using var vertices = factory.CreateBuffer(new(6 * VertexBytes, GpuBufferUsage.VertexBuffer));
        using var instances = factory.CreateBuffer(new(3 * InstanceBytes, GpuBufferUsage.VertexBuffer));
        using var commands = factory.CreateCommandList();

        GeometryVertex[] triangles =
        [
            new(-1, -1, 0.25f), new(3, -1, 0.25f), new(-1, 3, 0.25f),
            new(-1, -1, 0.75f), new(3, -1, 0.75f), new(-1, 3, 0.75f),
        ];
        Vector4[] tints = [new(4, 1, 1, 1), new(0, 1, 0, 0), new(0, 0, 1, 0)];

        commands.Begin();
        commands.UpdateBuffer<GeometryVertex>(vertices, 0, triangles);
        commands.UpdateBuffer<Vector4>(instances, 0, tints);
        commands.SetFramebuffer(frame);
        commands.ClearDepthStencil(1);
        commands.SetPipeline(pipeline);
        commands.SetVertexBuffer(0, vertices);
        commands.SetVertexBuffer(1, instances);
        commands.Draw(3, 1, nearFirst ? 0u : 3u, nearFirst ? 1u : 2u);
        commands.Draw(3, 1, nearFirst ? 3u : 0u, nearFirst ? 2u : 1u);
        commands.End();
        device.Submit(commands);

        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 },
            GpuReadback.ToRgba(device, output, 2, 2));
        AssertValidated(device);
    }

    static void AssertGeometryPixels(IGpuDevice device, IGpuTexture output)
    {
        Assert.Equal(new byte[]
        {
            255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
            255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
        }, GpuReadback.ToRgba(device, output, 4, 2));
    }

    static GpuShaderProgram GeometryProgram()
        => GpuShaderBundle.FromAssembly(typeof(CandidateTests).Assembly).Get("draw-geometry");

    static IGpuPipeline CreateGeometryPipeline(IGpuResourceFactory factory, GpuPixelFormat? depth = null)
    {
        using var shader = factory.CreateShaders(GeometryProgram());
        return factory.CreateGraphicsPipeline(GeometryPipelineDescription(shader, depth));
    }

    static GpuPipelineDescription GeometryPipelineDescription(IGpuShaderSet shaders, GpuPixelFormat? depth = null)
        => new()
        {
            ShaderSet = shaders,
            ResourceLayouts = [],
            VertexLayouts =
            [
                new(VertexBytes, 0, [new("position", GpuVertexElementFormat.Float3), new("tint", GpuVertexElementFormat.Float3)]),
                new(0, 1, [new("instance", GpuVertexElementFormat.Float4)]),
            ],
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
            DepthStencil = depth.HasValue ? new(true, true, GpuComparison.Less) : GpuDepthStencilState.Disabled,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            Outputs = new(depth, DrawFormat),
        };

    readonly record struct GeometryVertex(Vector3 Position, Vector3 Tint, Vector2 Padding)
    {
        public GeometryVertex(float x, float y, float z = 0) : this(new(x, y, z), Vector3.One, Vector2.Zero) { }
    }

    sealed class IndexedDrawBuffers : System.IDisposable
    {
        readonly GpuIndexFormat _format;
        public IGpuBuffer Indices { get; }
        public IGpuBuffer Vertices { get; }
        public IGpuBuffer Instances { get; }

        public IndexedDrawBuffers(IGpuDevice device, GpuIndexFormat format, GpuBufferUsage stagingRole = 0)
        {
            _format = format;
            var factory = device.Factory;
            var vertexUsage = Usage(GpuBufferUsage.VertexBuffer, stagingRole);
            var indexUsage = Usage(GpuBufferUsage.IndexBuffer, stagingRole);
            GeometryVertex[] quad = [new(4, 4), new(-1, -1), new(-1, 1), new(0, -1), new(0, 1), new(4, 4)];
            Vector4[] tints = [new(4, 1, 1, 1), new(4, 1, 1, 1), new(0, 1, 0, 0), new(1, 0, 1, 0)];
            Vertices = factory.CreateBuffer(new((uint)quad.Length * VertexBytes, vertexUsage));
            Instances = factory.CreateBuffer(new((uint)tints.Length * InstanceBytes, GpuBufferUsage.VertexBuffer));
            device.UpdateBuffer<GeometryVertex>(Vertices, 0, quad);
            device.UpdateBuffer<Vector4>(Instances, 0, tints);
            if (format == GpuIndexFormat.UInt16)
            {
                ushort[] indices = [5, 5, 5, 1, 2, 3, 3, 2, 4, 5];
                Indices = factory.CreateBuffer(new((uint)indices.Length * sizeof(ushort), indexUsage));
                device.UpdateBuffer<ushort>(Indices, 0, indices);
            }
            else
            {
                uint[] indices = [5, 5, 1, 2, 3, 3, 2, 4, 5];
                Indices = factory.CreateBuffer(new((uint)indices.Length * sizeof(uint), indexUsage));
                device.UpdateBuffer<uint>(Indices, 0, indices);
            }
        }

        static GpuBufferUsage Usage(GpuBufferUsage role, GpuBufferUsage stagingRole)
            => role == stagingRole ? role | GpuBufferUsage.Staging : role;

        public void BindVertices(IGpuCommandList commands)
        {
            commands.SetVertexBuffer(0, Vertices, VertexBytes);
            commands.SetVertexBuffer(1, Instances, InstanceBytes);
        }

        public void BindIndex(IGpuCommandList commands) => commands.SetIndexBuffer(Indices, _format);

        public void Draw(IGpuCommandList commands)
            => commands.DrawIndexed(6, 2, _format == GpuIndexFormat.UInt16 ? 3u : 2u, BaseVertex, FirstInstance);

        public void Dispose()
        {
            Indices.Dispose();
            Instances.Dispose();
            Vertices.Dispose();
        }
    }
}
