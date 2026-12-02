using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// THE SEAM'S IN-LIST STORAGE BUFFER ORDERING, on a real device: compute rule 2 on
    /// <see cref="IGpuCommandList"/>. A dispatch or a draw that reads a storage buffer an earlier dispatch in the
    /// SAME list wrote sees the write, with no barrier call and no drain between them.
    /// <para>
    /// <see cref="ReductionAndDrawShareOneSubmission"/> is <see cref="ComputeBufferGpuTests"/>' 4096-value
    /// reduction with both passes and a vertex-stage reader of the total in one list and one submission.
    /// <see cref="ARestoredPipelinesReaderObservesTheDispatchWrite"/> puts a pipeline that cannot reach the
    /// written buffer between the writer and the reader, so the reader's draw is the first one that binds it.
    /// </para>
    /// </summary>
    public sealed class ComputeBufferOrderingGpuTests
    {
        const uint GroupSize = 256;
        const uint Count = 4096;
        const uint Groups = Count / GroupSize;
        const int Size = 16;

        [StructLayout(LayoutKind.Sequential)]
        struct ReduceParams
        {
            public uint Count;
            public uint Pad0, Pad1, Pad2;
        }

        static GpuShaderBundle OrderingPrograms()
            => GpuShaderBundle.FromAssembly(typeof(ComputeBufferOrderingGpuTests).Assembly);

        [GpuFact]
        public void ReductionAndDrawShareOneSubmission()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice device = gpu.GpuDevice;
            Assert.True(device.Capabilities.SupportsCompute, $"{device.Backend} reports no compute support");
            IGpuResourceFactory f = device.Factory;

            var programs = OrderingPrograms();
            using IGpuComputeShader shader = f.CreateComputeShader(programs.GetCompute("compute-order-reduce"));
            using IGpuResourceLayout layout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Params", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
                new GpuResourceLayoutElement("SrcBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute),
                new GpuResourceLayoutElement("DstBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
            using IGpuComputePipeline reduce = f.CreateComputePipeline(new GpuComputePipelineDescription(shader, layout));

            using IGpuBuffer src = f.CreateBuffer(new GpuBufferDescription(
                Count * sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
            using IGpuBuffer partials = f.CreateBuffer(new GpuBufferDescription(
                Groups * sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
            using IGpuBuffer total = f.CreateBuffer(new GpuBufferDescription(
                4 * sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));

            var values = new uint[Count];
            for (uint i = 0; i < Count; i++) values[i] = i + 1;
            device.UpdateBuffer(src, 0, values);

            using IGpuBuffer paramsPass1 = Uniform(device, new ReduceParams { Count = Count });
            using IGpuBuffer paramsPass2 = Uniform(device, new ReduceParams { Count = Groups });
            using IGpuResourceSet setPass1 = f.CreateResourceSet(new GpuResourceSetDescription(layout, paramsPass1, src, partials));
            using IGpuResourceSet setPass2 = f.CreateResourceSet(new GpuResourceSetDescription(layout, paramsPass2, partials, total));

            using IGpuTexture target = Target(f);
            using IGpuFramebuffer fb = f.CreateFramebuffer(null, target);
            using IGpuResourceLayout readerLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("TotalBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex)));
            using IGpuResourceSet readerSet = f.CreateResourceSet(new GpuResourceSetDescription(readerLayout, total));
            using IGpuShaderSet readerShaders = f.CreateShaders(programs.Get("compute-order-total"));
            using IGpuPipeline reader = f.CreateGraphicsPipeline(Pipeline(readerShaders, fb, readerLayout));
            using IGpuBuffer vertices = FullscreenTriangle(device);

            // ONE list, ONE submission: pass 1, pass 2 reading pass 1's partials, and a draw reading pass 2's total.
            using (IGpuCommandList cl = f.CreateCommandList())
            {
                cl.Begin();
                cl.SetComputePipeline(reduce);
                cl.SetComputeResourceSet(0, setPass1);
                cl.Dispatch(Groups, 1, 1);
                cl.SetComputeResourceSet(0, setPass2);
                cl.Dispatch(1, 1, 1);

                cl.SetFramebuffer(fb);
                cl.ClearColorTarget(0, Color.Black);
                cl.SetPipeline(reader);
                cl.SetVertexBuffer(0, vertices);
                cl.SetGraphicsResourceSet(0, readerSet);
                cl.Draw(3);
                cl.End();
                device.Submit(cl);
                device.WaitForIdle();
            }

            Assert.Equal(8390656u, GpuReadback.ReadBuffer<uint>(device, total, 1)[0]);
            Assert.Equal(new byte[] { 0, 255, 0, 255 }, Centre(device, target));
        }

        /// <summary>
        /// A pipeline that declares only set 0 draws between the writer and the reader, then the two-set pipeline
        /// is restored and its draw reads the written value. The sets are rebound after each switch because that
        /// is the portable contract (Direct3D 11 forgets its records on a pipeline switch). The native Vulkan
        /// record keeps set 1 across the switch and only asks about it again once the restored layout declares
        /// it, which <c>VulkanComputeHazardWalkTests</c> pins device-free without the rebind.
        /// </summary>
        [GpuFact]
        public void ARestoredPipelinesReaderObservesTheDispatchWrite()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice device = gpu.GpuDevice;
            Assert.True(device.Capabilities.SupportsCompute, $"{device.Backend} reports no compute support");
            IGpuResourceFactory f = device.Factory;

            using IGpuBuffer valueBuffer = f.CreateBuffer(new GpuBufferDescription(
                16, GpuBufferUsage.StructuredBufferReadWrite, 16));
            device.UpdateBuffer(valueBuffer, 0, new Vector4(0f, 1f, 0f, 1f));
            using IGpuBuffer tint = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
            device.UpdateBuffer(tint, 0, new Vector4(1f, 0f, 0f, 1f));

            var programs = OrderingPrograms();
            using IGpuComputeShader writerShader = f.CreateComputeShader(programs.GetCompute("compute-order-writer"));
            using IGpuResourceLayout writerLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("ValueBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
            using IGpuResourceSet writerSet = f.CreateResourceSet(new GpuResourceSetDescription(writerLayout, valueBuffer));
            using IGpuComputePipeline writer = f.CreateComputePipeline(new GpuComputePipelineDescription(writerShader, writerLayout));

            using IGpuTexture target = Target(f);
            using IGpuFramebuffer fb = f.CreateFramebuffer(null, target);
            using IGpuResourceLayout tintLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));
            using IGpuResourceLayout valueLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("ValueBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex)));
            using IGpuResourceSet tintSet = f.CreateResourceSet(new GpuResourceSetDescription(tintLayout, tint));
            using IGpuResourceSet valueSet = f.CreateResourceSet(new GpuResourceSetDescription(valueLayout, valueBuffer));
            using IGpuShaderSet tintShaders = f.CreateShaders(programs.Get("compute-order-tint"));
            using IGpuShaderSet valueShaders = f.CreateShaders(programs.Get("compute-order-reader"));
            using IGpuPipeline dropping = f.CreateGraphicsPipeline(Pipeline(tintShaders, fb, tintLayout));
            using IGpuPipeline restoring = f.CreateGraphicsPipeline(Pipeline(valueShaders, fb, tintLayout, valueLayout));
            using IGpuBuffer vertices = FullscreenTriangle(device);

            using (IGpuCommandList cl = f.CreateCommandList())
            {
                cl.Begin();
                cl.SetFramebuffer(fb);
                cl.ClearColorTarget(0, Color.Black);
                cl.SetPipeline(restoring);
                cl.SetGraphicsResourceSet(0, tintSet);
                cl.SetGraphicsResourceSet(1, valueSet);

                cl.SetComputePipeline(writer);
                cl.SetComputeResourceSet(0, writerSet);
                cl.Dispatch(1, 1, 1);

                cl.SetPipeline(dropping);
                cl.SetVertexBuffer(0, vertices);
                cl.SetGraphicsResourceSet(0, tintSet);
                cl.Draw(3);

                cl.SetPipeline(restoring);
                cl.SetGraphicsResourceSet(0, tintSet);
                cl.SetGraphicsResourceSet(1, valueSet);
                cl.Draw(3);
                cl.End();
                device.Submit(cl);
                device.WaitForIdle();
            }

            Assert.Equal(new byte[] { 0, 0, 255, 255 }, Centre(device, target));
        }

        /// <summary>The first draw must finish reading green before compute overwrites its source with blue.</summary>
        [GpuFact]
        public void ADrawReadsTheOldValueBeforeALaterDispatchOverwritesIt()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice device = gpu.GpuDevice;
            Assert.True(device.Capabilities.SupportsCompute, $"{device.Backend} reports no compute support");
            IGpuResourceFactory f = device.Factory;

            using IGpuBuffer values = f.CreateBuffer(new GpuBufferDescription(
                16, GpuBufferUsage.StructuredBufferReadWrite, 16));
            device.UpdateBuffer(values, 0, new Vector4(0f, 1f, 0f, 1f));
            using IGpuBuffer tint = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
            device.UpdateBuffer(tint, 0, Vector4.One);

            using IGpuResourceLayout tintLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));
            using IGpuResourceLayout readerLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("ValueBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex)));
            using IGpuResourceSet tintSet = f.CreateResourceSet(new GpuResourceSetDescription(tintLayout, tint));
            using IGpuResourceSet readerSet = f.CreateResourceSet(new GpuResourceSetDescription(readerLayout, values));
            var programs = OrderingPrograms();
            using IGpuShaderSet readerShaders = f.CreateShaders(programs.Get("compute-order-reader"));
            using IGpuTexture before = Target(f);
            using IGpuTexture after = Target(f);
            using IGpuFramebuffer beforeFb = f.CreateFramebuffer(null, before);
            using IGpuFramebuffer afterFb = f.CreateFramebuffer(null, after);
            using IGpuPipeline reader = f.CreateGraphicsPipeline(Pipeline(readerShaders, beforeFb, tintLayout, readerLayout));
            using IGpuBuffer vertices = FullscreenTriangle(device);

            using IGpuComputeShader writerShader = f.CreateComputeShader(programs.GetCompute("compute-order-writer"));
            using IGpuResourceLayout writerLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("ValueBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
            using IGpuResourceSet writerSet = f.CreateResourceSet(new GpuResourceSetDescription(writerLayout, values));
            using IGpuComputePipeline writer = f.CreateComputePipeline(new GpuComputePipelineDescription(writerShader, writerLayout));

            using (IGpuCommandList cl = f.CreateCommandList())
            {
                cl.Begin();
                cl.SetFramebuffer(beforeFb);
                cl.ClearColorTarget(0, Color.Black);
                cl.SetPipeline(reader);
                cl.SetVertexBuffer(0, vertices);
                cl.SetGraphicsResourceSet(0, tintSet);
                cl.SetGraphicsResourceSet(1, readerSet);
                cl.Draw(3);

                cl.SetComputePipeline(writer);
                cl.SetComputeResourceSet(0, writerSet);
                cl.Dispatch(1, 1, 1);

                cl.SetFramebuffer(afterFb);
                cl.ClearColorTarget(0, Color.Black);
                cl.SetPipeline(reader);
                cl.SetGraphicsResourceSet(0, tintSet);
                cl.SetGraphicsResourceSet(1, readerSet);
                cl.Draw(3);
                cl.End();
                device.Submit(cl);
                device.WaitForIdle();
            }

            Assert.Equal(new byte[] { 0, 255, 0, 255 }, Centre(device, before));
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, Centre(device, after));
        }

        static IGpuBuffer Uniform(IGpuDevice device, ReduceParams value)
        {
            IGpuBuffer b = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
            device.UpdateBuffer(b, 0, value);
            return b;
        }

        static IGpuBuffer FullscreenTriangle(IGpuDevice device)
        {
            Vector2[] positions = [new(-1, -1), new(3, -1), new(-1, 3)];
            var vertices = device.Factory.CreateBuffer(new(3 * 2 * sizeof(float), GpuBufferUsage.VertexBuffer));
            try
            {
                device.UpdateBuffer(vertices, 0, positions);
                return vertices;
            }
            catch
            {
                vertices.Dispose();
                throw;
            }
        }

        static IGpuTexture Target(IGpuResourceFactory f) => f.CreateTexture(GpuTextureDescription.Texture2D(
            Size, Size, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

        static byte[] Centre(IGpuDevice device, IGpuTexture target)
        {
            byte[] rgba = GpuReadback.ToRgba(device, target, Size, Size);
            int i = ((Size / 2) * Size + Size / 2) * 4;
            return new[] { rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] };
        }

        static GpuPipelineDescription Pipeline(IGpuShaderSet shaders, IGpuFramebuffer fb,
            params IGpuResourceLayout[] layouts) => new()
            {
                BlendFactor = Vector4.Zero,
                BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                DepthStencil = GpuDepthStencilState.Disabled,
                Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = layouts,
                ShaderSet = shaders,
                VertexLayouts = [new GpuVertexLayoutDescription(new GpuVertexElement("Position", GpuVertexElementFormat.Float2))],
                Outputs = fb.Outputs,
            };
    }
}
