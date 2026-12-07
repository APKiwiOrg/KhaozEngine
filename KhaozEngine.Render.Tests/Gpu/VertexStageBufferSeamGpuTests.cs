using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Primitives;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Verifies vertex-stage structured buffers and first-instance indexing across the native backends.</summary>
public sealed class VertexStageBufferSeamGpuTests
{
    const int Size = 64;
    const int Cells = 8;

    [StructLayout(LayoutKind.Sequential)]
    struct Entry
    {
        public Vector4 Place;    // xy = the cell centre in NDC, z = the half size in NDC
        public Vector4 Colour;
    }

    static readonly Vector4[] Colours =
    {
        new(1f, 0f, 0f, 1f), new(0f, 1f, 0f, 1f), new(0f, 0f, 1f, 1f), new(1f, 1f, 0f, 1f),
        new(1f, 0f, 1f, 1f), new(0f, 1f, 1f, 1f), new(1f, 1f, 1f, 1f), new(1f, .5f, 0f, 1f),
    };

    static readonly Vector2[] Corners = { new(-1f, -1f), new(1f, -1f), new(1f, 1f), new(-1f, 1f) };
    static readonly ushort[] Indices = { 0, 1, 2, 0, 2, 3, 0, 0 };        // padded to 16 bytes, six are drawn
    static readonly float[] Slots = { 7f, 6f, 5f, 4f, 3f, 2f, 1f, 0f };  // instance i reads entry 7 - i
    static readonly int[] Drawn = { 1, 2, 3, 7 };                         // instances 4 to 6 and 0

    [GpuFact]
    public void AVertexStageStructuredBufferIsIndexedByAnInstanceRateSlotFromTheFirstInstance()
    {
        using GpuDeviceContext ctx = GpuDeviceContext.CreateHeadless();
        IGpuDevice gd = ctx.GpuDevice;
        IGpuResourceFactory f = gd.Factory;

        Entry[] entries = Entries(colourScale: 1f);
        uint entryBytes = (uint)Marshal.SizeOf<Entry>();
        using IGpuTexture target = CreateTarget(f);
        using IGpuFramebuffer fb = f.CreateFramebuffer(null, target);
        using IGpuBuffer entryBuffer = f.CreateBuffer(new GpuBufferDescription(
            Cells * entryBytes, GpuBufferUsage.StructuredBufferReadOnly, entryBytes));
        using IGpuBuffer cornerBuffer = f.CreateBuffer(new GpuBufferDescription(4 * 8, GpuBufferUsage.VertexBuffer));
        using IGpuBuffer slotBuffer = f.CreateBuffer(new GpuBufferDescription(Cells * 4, GpuBufferUsage.VertexBuffer));
        using IGpuBuffer indexBuffer = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.IndexBuffer));
        var program = GpuShaderBundle.FromAssembly(typeof(VertexStageBufferSeamGpuTests).Assembly)
            .Get("landing12Graphics.vertex-storage");
        using IGpuShaderSet shaders = f.CreateShaders(program);
        using IGpuResourceLayout layout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Entries", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex)));
        using IGpuResourceSet set = f.CreateResourceSet(new GpuResourceSetDescription(layout, entryBuffer));
        using IGpuPipeline pipeline = f.CreateGraphicsPipeline(Pipeline(shaders, fb, new[] { layout },
            new GpuVertexLayoutDescription(new GpuVertexElement("Corner", GpuVertexElementFormat.Float2)),
            new GpuVertexLayoutDescription(stride: 4, instanceStepRate: 1,
                elements: new[] { new GpuVertexElement("ISlot", GpuVertexElementFormat.Float1) })));

        using IGpuCommandList cl = f.CreateCommandList();
        using (GpuRecording.Open(gd, cl, nameof(VertexStageBufferSeamGpuTests)))
        {
            cl.UpdateBuffer<Entry>(entryBuffer, 0, entries);
            cl.UpdateBuffer<Vector2>(cornerBuffer, 0, Corners);
            cl.UpdateBuffer<float>(slotBuffer, 0, Slots);
            cl.UpdateBuffer<ushort>(indexBuffer, 0, Indices);
            cl.SetFramebuffer(fb);
            cl.ClearColorTarget(0, Color.Black);
            cl.SetPipeline(pipeline);
            cl.SetGraphicsResourceSet(0, set);
            cl.SetVertexBuffer(0, cornerBuffer);
            cl.SetVertexBuffer(1, slotBuffer);
            cl.SetIndexBuffer(indexBuffer, GpuIndexFormat.UInt16);
            cl.DrawIndexed(6, 3, 0, 0, 4);   // instances 4, 5 and 6 read slots 3, 2 and 1
            cl.DrawIndexed(6, 1, 0, 0, 0);   // instance 0 reads slot 7
        }
        gd.Submit(cl);
        gd.WaitForIdle();

        AssertRow(GpuReadback.ToRgba(gd, target, Size, Size), "one set, slot 1");
    }

    [GpuFact]
    public void TheRigidMotionVariantsTwoSetShapeIndexesTheBufferFromTheSlotAtLocationFifteen()
    {
        using GpuDeviceContext ctx = GpuDeviceContext.CreateHeadless();
        IGpuDevice gd = ctx.GpuDevice;
        IGpuResourceFactory f = gd.Factory;

        Entry[] entries = Entries(colourScale: .5f);
        var vertices = new float[4 * 16];     // Position, Normal, Color, TexCoord and Tangent are 16 floats
        for (int v = 0; v < 4; v++)
            (vertices[v * 16], vertices[v * 16 + 1]) = (Corners[v].X, Corners[v].Y);
        var instances = new float[Cells * 32];  // the model pass's 128-byte instance row, all zero
        uint entryBytes = (uint)Marshal.SizeOf<Entry>();

        using IGpuTexture target = CreateTarget(f);
        using IGpuFramebuffer fb = f.CreateFramebuffer(null, target);
        using IGpuBuffer frame = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
        using IGpuBuffer pointLights = f.CreateBuffer(new GpuBufferDescription(
            48, GpuBufferUsage.StructuredBufferReadOnly, 48));
        using IGpuBuffer clusters = f.CreateBuffer(new GpuBufferDescription(
            16, GpuBufferUsage.StructuredBufferReadOnly, 16));
        using IGpuTexture map = f.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using IGpuSampler sampler = f.CreateSampler(GpuSamplerDescription.Point);
        using IGpuBuffer motionFrame = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
        using IGpuBuffer entryBuffer = f.CreateBuffer(new GpuBufferDescription(
            Cells * entryBytes, GpuBufferUsage.StructuredBufferReadOnly, entryBytes));
        using IGpuBuffer vertexBuffer = f.CreateBuffer(new GpuBufferDescription(4 * 64, GpuBufferUsage.VertexBuffer));
        using IGpuBuffer instanceBuffer = f.CreateBuffer(new GpuBufferDescription(
            Cells * 128, GpuBufferUsage.VertexBuffer));
        using IGpuBuffer slotBuffer = f.CreateBuffer(new GpuBufferDescription(Cells * 4, GpuBufferUsage.VertexBuffer));
        using IGpuBuffer indexBuffer = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.IndexBuffer));
        gd.UpdateTexture(map, new byte[4], 0, 0, 1, 1);

        var program = GpuShaderBundle.FromAssembly(typeof(VertexStageBufferSeamGpuTests).Assembly)
            .Get("landing12Graphics.rigid-motion-storage");
        using IGpuShaderSet shaders = f.CreateShaders(program);
        // Set 0 uses one b and eight t registers, so the motion set starts at b1 and t8 on Direct3D 11.
        using IGpuResourceLayout modelLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer,
                GpuShaderStages.Vertex | GpuShaderStages.Fragment),
            FragmentOnly("PointLights", GpuResourceKind.StructuredBufferReadOnly),
            FragmentOnly("PointLightClusters", GpuResourceKind.StructuredBufferReadOnly),
            FragmentOnly("Albedo", GpuResourceKind.TextureReadOnly),
            FragmentOnly("NormalMap", GpuResourceKind.TextureReadOnly),
            FragmentOnly("RoughnessMap", GpuResourceKind.TextureReadOnly),
            FragmentOnly("Sampler", GpuResourceKind.Sampler),
            FragmentOnly("ShadowMap", GpuResourceKind.TextureReadOnly),
            FragmentOnly("ShadowSamp", GpuResourceKind.Sampler),
            FragmentOnly("PointShadowMap", GpuResourceKind.TextureReadOnly),
            FragmentOnly("PointShadowTransientMap", GpuResourceKind.TextureReadOnly)));
        // The rigid variant's set 1 as ModelMotionResources declares it, vertex stage only.
        using IGpuResourceLayout motionLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("MotionFrame", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex),
            new GpuResourceLayoutElement("PreviousInstanceTransforms", GpuResourceKind.StructuredBufferReadOnly,
                GpuShaderStages.Vertex)));
        using IGpuResourceSet modelSet = f.CreateResourceSet(new GpuResourceSetDescription(modelLayout,
            frame, pointLights, clusters, map, map, map, sampler, map, sampler, map, map));
        using IGpuResourceSet motionSet = f.CreateResourceSet(new GpuResourceSetDescription(
            motionLayout, motionFrame, entryBuffer));
        using IGpuPipeline pipeline = f.CreateGraphicsPipeline(Pipeline(shaders, fb, new[] { modelLayout, motionLayout },
            new GpuVertexLayoutDescription(
                new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Normal", GpuVertexElementFormat.Float3),
                new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
                new GpuVertexElement("TexCoord", GpuVertexElementFormat.Float2),
                new GpuVertexElement("Tangent", GpuVertexElementFormat.Float4)),
            new GpuVertexLayoutDescription(stride: 128, instanceStepRate: 1, elements: new GpuVertexElement[]
            {
                new("IModel0", GpuVertexElementFormat.Float4), new("IModel1", GpuVertexElementFormat.Float4),
                new("IModel2", GpuVertexElementFormat.Float4), new("IModel3", GpuVertexElementFormat.Float4),
                new("ITint", GpuVertexElementFormat.Float4), new("IEmissive", GpuVertexElementFormat.Float4),
                new("ISpecParams", GpuVertexElementFormat.Float4), new("IDynamic", GpuVertexElementFormat.Float1),
                new("IDissolve", GpuVertexElementFormat.Float2), new("IDissolveComplement", GpuVertexElementFormat.Float1),
            }),
            new GpuVertexLayoutDescription(stride: 4, instanceStepRate: 1,
                elements: new[] { new GpuVertexElement("IMotionSlot", GpuVertexElementFormat.Float1) })));

        using IGpuCommandList cl = f.CreateCommandList();
        using (GpuRecording.Open(gd, cl, nameof(VertexStageBufferSeamGpuTests)))
        {
            cl.UpdateBuffer(frame, 0, new Vector4(1f, 0f, 0f, 0f));
            cl.UpdateBuffer<byte>(pointLights, 0, new byte[48]);
            cl.UpdateBuffer<byte>(clusters, 0, new byte[16]);
            cl.UpdateBuffer(motionFrame, 0, new Vector4(2f));
            cl.UpdateBuffer<Entry>(entryBuffer, 0, entries);
            cl.UpdateBuffer<float>(vertexBuffer, 0, vertices);
            cl.UpdateBuffer<float>(instanceBuffer, 0, instances);
            cl.UpdateBuffer<float>(slotBuffer, 0, Slots);
            cl.UpdateBuffer<ushort>(indexBuffer, 0, Indices);
            cl.SetFramebuffer(fb);
            cl.ClearColorTarget(0, Color.Black);
            cl.SetPipeline(pipeline);
            cl.SetGraphicsResourceSet(0, modelSet);
            cl.SetGraphicsResourceSet(1, motionSet);
            cl.SetVertexBuffer(0, vertexBuffer);
            cl.SetVertexBuffer(1, instanceBuffer);
            cl.SetVertexBuffer(2, slotBuffer);
            cl.SetIndexBuffer(indexBuffer, GpuIndexFormat.UInt16);
            cl.DrawIndexed(6, 3, 0, 0, 4);   // instances 4, 5 and 6 read slots 3, 2 and 1
            cl.DrawIndexed(6, 1, 0, 0, 0);   // instance 0 reads slot 7
        }
        gd.Submit(cl);
        gd.WaitForIdle();

        AssertRow(GpuReadback.ToRgba(gd, target, Size, Size), "two sets, slot 2 at location 15");
    }

    [Fact]
    public void TheRigidMotionShapePutsThePreviousTransformsAtVertexRegisterT8OnDirect3D11()
    {
        var program = GpuShaderBundle.FromAssembly(typeof(VertexStageBufferSeamGpuTests).Assembly)
            .Get("landing12Graphics.rigid-motion-storage");
        Assert.Matches(@"\bByteAddressBuffer\s+PreviousInstanceTransforms\w*\s*:\s*register\(t8\)", program.Vertex.Hlsl);
        Assert.Equal("b0 b1 t8", Registers(program.Vertex.Hlsl));
        Assert.Equal("b0 s0 s1 t0 t1 t2 t3 t4 t5 t6 t7", Registers(program.Fragment.Hlsl));
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        AssertFxcRawBuffer(program);
    }

    [SupportedOSPlatform("windows")]
    static void AssertFxcRawBuffer(GpuShaderProgram program)
    {
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.Matches(@"\bdcl_resource_raw\s+t8\b", D3D11FxcValidationTests.Disassemble(compiled.VertexDxbc));
    }

    static string Registers(string hlsl)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(hlsl, @"register\(([btsu]\d+)\)")) names.Add(m.Groups[1].Value);
        return string.Join(' ', names);
    }

    [Fact]
    public void InstanceIndexOnDirect3D11LeavesOutTheFirstInstance()
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(VertexStageBufferSeamGpuTests).Assembly);
        var program = bundle.Get("landing12D3D11.instance-index");
        var offset = bundle.Get("landing12D3D11.instance-index", "offset");

        Assert.Contains("SV_InstanceID", program.Vertex.Hlsl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BaseInstance", program.Vertex.Hlsl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SV_InstanceID", offset.Vertex.Hlsl, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BaseInstance", offset.Vertex.Hlsl, StringComparison.OrdinalIgnoreCase);
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        var (direct, listing) = InspectFxcInstanceOutput(program);
        Assert.True(direct, listing);
        var (shifted, offsetListing) = InspectFxcInstanceOutput(offset);
        Assert.False(shifted, offsetListing);
    }

    [Theory]
    [InlineData("mov o3.w, r4.yyyy", true)]
    [InlineData("mov o3.w, r4.zzzz", false)]
    [InlineData("add o3.w, r4.yyyy, l(4.0)", false)]
    [InlineData("ld_raw o3.w, l(0), t0.xyzw", false)]
    public void TheInstanceOutputProofFollowsTheReflectedLane(string write, bool direct)
    {
        string listing = $"""
            vs_5_0
            mov r2.y, v1.zzzz
            itof r4.y, r2.yyyy
            {write}
            ret
            """;
        Assert.Equal(direct, D3D11InstanceIndexDxbc.WritesDirectSignedConversion(listing, (1, 0b0100), (3, 0b1000)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static (bool Direct, string Listing) InspectFxcInstanceOutput(GpuShaderProgram program)
    {
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var reflection = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        var instance = Assert.Single(reflection.InputParameters);
        Assert.Equal(new D3D11ShaderInputSemantic("SV_InstanceID", 0),
            new D3D11ShaderInputSemantic(instance.SemanticName, (uint)instance.SemanticIndex));
        var slot = Assert.Single(reflection.OutputParameters, row =>
            string.Equals(row.SemanticName, "TEXCOORD", StringComparison.OrdinalIgnoreCase) && row.SemanticIndex == 0);
        Assert.Equal(Vortice.Direct3D.RegisterComponentType.Float32, slot.ComponentType);
        string listing = D3D11FxcValidationTests.Disassemble(compiled.VertexDxbc);
        Assert.DoesNotContain("dcl_constantbuffer", listing);
        return (D3D11InstanceIndexDxbc.WritesDirectSignedConversion(listing,
            ((uint)instance.Register, (uint)instance.UsageMask), ((uint)slot.Register, (uint)slot.UsageMask)), listing);
    }

    static Entry[] Entries(float colourScale)
    {
        var entries = new Entry[Cells];
        for (int k = 0; k < Cells; k++)
            entries[k] = new Entry { Place = new Vector4(-1f + (2f * k + 1f) / Cells, 0f, .1f, 0f), Colour = Colours[k] * colourScale };
        return entries;
    }

    static IGpuTexture CreateTarget(IGpuResourceFactory f) => f.CreateTexture(GpuTextureDescription.Texture2D(Size, Size,
        GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

    static GpuResourceLayoutElement FragmentOnly(string name, GpuResourceKind kind) =>
        new(name, kind, GpuShaderStages.Fragment);

    static GpuPipelineDescription Pipeline(IGpuShaderSet shaders, IGpuFramebuffer fb, IGpuResourceLayout[] layouts,
        params GpuVertexLayoutDescription[] vertexLayouts) => new()
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = layouts,
            ShaderSet = shaders,
            VertexLayouts = new List<GpuVertexLayoutDescription>(vertexLayouts),
            Outputs = fb.Outputs,
        };

    static Vector3 Expected(int k) =>
        Array.IndexOf(Drawn, k) >= 0 ? new Vector3(Colours[k].X, Colours[k].Y, Colours[k].Z) : Vector3.Zero;

    /// <summary>
    /// Read all eight cells of the middle row, then assert once. The message prints the whole row and the failure the
    /// row implies, because which cells lit says which half of the seam broke.
    /// </summary>
    static void AssertRow(byte[] rgba, string shape)
    {
        var row = new Vector3[Cells];
        var lit = new bool[Cells];
        bool right = true, litAsDrawn = true;
        for (int k = 0; k < Cells; k++)
        {
            int i = ((Size / 2) * Size + (Size / Cells) * k + Size / Cells / 2) * 4;
            row[k] = new Vector3(rgba[i], rgba[i + 1], rgba[i + 2]) / 255f;
            lit[k] = MathF.Max(row[k].X, MathF.Max(row[k].Y, row[k].Z)) > .25f;
            right &= Vector3.Distance(row[k], Expected(k)) < .02f;
            litAsDrawn &= lit[k] == Array.IndexOf(Drawn, k) >= 0;
        }
        if (right) return;

        string diagnosis =
            Array.TrueForAll(lit, l => !l)
                ? "Every cell is black, so the vertex stage read nothing from the structured buffer or the uniform "
                    + "block, or no draw reached the target."
            : lit[5] && lit[6] && lit[7] && !lit[1] && !lit[2] && !lit[3]
                ? "Cells 5 to 7 lit with 1 to 3 black, so the instance-rate slot ignored the draw's first instance."
            : litAsDrawn
                ? "The right cells lit in the wrong colours, so a uniform block or an entry was read from the "
                    + "wrong place."
            : "The lit cells match no single failure, so the slots reached the wrong entries.";

        var text = new StringBuilder(FormattableString.Invariant($"{shape}: {diagnosis} Row, cell 0 at the left:"));
        for (int k = 0; k < Cells; k++)
        {
            Vector3 got = row[k] * 255f, want = Expected(k) * 255f;
            text.Append(FormattableString.Invariant(
                $"\n  cell {k}: read ({got.X:0}, {got.Y:0}, {got.Z:0}), expected ({want.X:0}, {want.Y:0}, {want.Z:0})"));
        }
        Assert.Fail(text.ToString());
    }
}
