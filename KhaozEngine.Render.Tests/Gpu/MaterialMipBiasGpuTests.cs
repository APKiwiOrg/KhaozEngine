using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Verifies exact mip shifts and byte-identical zero bias through the shared model and ground sampling functions.</summary>
    [Collection("NativeDeviceLifecycle")]
    public sealed class MaterialMipBiasGpuTests
    {
        const uint TexSize = 64, Levels = 7;

        /// <summary>The hue of each mip level, 0 to 6, as the channels that are on.</summary>
        static readonly (bool R, bool G, bool B)[] Hues =
        {
            (true, false, false), (false, true, false), (false, false, true), (true, true, false),
            (false, true, true), (true, false, true), (true, true, true),
        };

        /// <summary>A 16 by 16 target over the 64 texel texture: four texels a pixel on both axes, so LOD 2
        /// everywhere.</summary>
        const uint BandTarget = 16;

        /// <summary>A 64 by 64 field whose LOD runs from magnification at the top to past the last level at the bottom,
        /// anisotropic and fractional almost everywhere.</summary>
        const uint FieldTarget = 64;

        public enum Path { Model, Ground }

        public enum SamplerKind { Point, Trilinear, Anisotropic }

        static readonly Lazy<GpuShaderBundle> Bundle = new(() =>
            GpuShaderBundle.FromAssembly(typeof(MaterialMipBiasGpuTests).Assembly));

        readonly ITestOutputHelper _out;

        public MaterialMipBiasGpuTests(ITestOutputHelper output) => _out = output;

        [GpuTheory]
        [InlineData(Path.Model, SamplerKind.Point, "model-band")]
        [InlineData(Path.Model, SamplerKind.Trilinear, "model-band")]
        [InlineData(Path.Model, SamplerKind.Anisotropic, "model-band")]
        [InlineData(Path.Ground, SamplerKind.Point, "ground-band")]
        [InlineData(Path.Ground, SamplerKind.Trilinear, "ground-band")]
        public void ABiasMovesTheTapByExactlyThatManyLevels(Path path, SamplerKind kind, string expectedVariant)
        {
            using var rig = new Rig();
            foreach (int bias in new[] { -2, -1, 0, 1 })
            {
                byte[] rgba = rig.Draw(path, biased: true, kind, BandTarget, field: false, bias, expectedVariant);
                int want = 2 + bias;
                int[] seen = LevelHistogram(rgba);
                _out.WriteLine($"{path} {kind} bias {bias}: levels {string.Join(",", seen)}");
                Assert.Equal((int)(BandTarget * BandTarget), seen[want]);
            }
        }

        [GpuTheory]
        [InlineData(Path.Model, SamplerKind.Point, "model-field-unbiased", "model-field")]
        [InlineData(Path.Model, SamplerKind.Trilinear, "model-field-unbiased", "model-field")]
        [InlineData(Path.Model, SamplerKind.Anisotropic, "model-field-unbiased", "model-field")]
        [InlineData(Path.Ground, SamplerKind.Point, "ground-field-unbiased", "ground-field")]
        [InlineData(Path.Ground, SamplerKind.Trilinear, "ground-field-unbiased", "ground-field")]
        [InlineData(Path.Ground, SamplerKind.Anisotropic, "ground-field-unbiased", "ground-field")]
        public void AZeroBiasIsTheUnbiasedTapToTheByte(Path path, SamplerKind kind, string unbiasedVariant, string biasedVariant)
        {
            using var rig = new Rig();
            byte[] plain = rig.Draw(path, biased: false, kind, FieldTarget, field: true, 0, unbiasedVariant);
            byte[] zero = rig.Draw(path, biased: true, kind, FieldTarget, field: true, 0, biasedVariant);

            int[] seen = LevelHistogram(plain);
            int levels = 0;
            foreach (int n in seen) if (n > 0) levels++;
            _out.WriteLine($"{path} {kind}: levels {string.Join(",", seen)}, distinct texels {Distinct(plain)}");
            Assert.True(levels >= 5, $"the field reached only {levels} levels, so it proves too little");

            int differing = 0;
            for (int i = 0; i < plain.Length; i += 4)
                if (plain.AsSpan(i, 4).SequenceEqual(zero.AsSpan(i, 4)) == false) differing++;
            Assert.True(differing == 0, $"{differing} of {plain.Length / 4} pixels moved under a zero bias");
        }

        /// <summary>How many pixels read each level, by hue: a channel is on when it is above half the
        /// brightest.</summary>
        static int[] LevelHistogram(byte[] rgba)
        {
            var seen = new int[Levels];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                int max = Math.Max(rgba[i], Math.Max(rgba[i + 1], rgba[i + 2]));
                var hue = (rgba[i] * 2 > max, rgba[i + 1] * 2 > max, rgba[i + 2] * 2 > max);
                int level = Array.IndexOf(Hues, hue);
                if (max > 0 && level >= 0) seen[level]++;
            }
            return seen;
        }

        static int Distinct(byte[] rgba)
        {
            var set = new HashSet<int>();
            for (int i = 0; i < rgba.Length; i += 4) set.Add(BitConverter.ToInt32(rgba, i));
            return set.Count;
        }

        /// <summary>The device, the mip-banded texture, the <c>Params</c> buffer and the samplers. Each path's
        /// anisotropic sampler is the one its passes bind: the model material sampler carries no sampler bias, the
        /// ground's carries +1 where the backend has one, so only the model path can expect an exact level.</summary>
        sealed class Rig : IDisposable
        {
            readonly GpuDeviceContext _gpu = GpuDeviceContext.CreateHeadless();
            readonly IGpuTexture _texture;
            readonly IGpuBuffer _params;
            readonly IGpuSampler _anisotropic;
            readonly IGpuSampler _materialAnisotropic;

            public Rig()
            {
                IGpuDevice device = _gpu.GpuDevice;
                IGpuResourceFactory f = device.Factory;
                _texture = f.CreateTexture(new GpuTextureDescription(
                    TexSize, TexSize, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled, Levels));
                for (uint level = 0; level < Levels; level++)
                {
                    uint size = TexSize >> (int)level;
                    device.UpdateTexture(_texture, Band(level, size), 0, 0, size, size, level, 0);
                }
                _params = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
                // The ground passes' default sampler: 16x anisotropy and a +1 sampler bias where the backend has one.
                _anisotropic = f.CreateSampler(new GpuSamplerDescription(GpuSamplerFilter.Anisotropic,
                    GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap,
                    maximumAnisotropy: 16, mipLodBias: 1));
                // The model material sampler at the default anisotropy (ModelRenderer.MaterialSampling).
                _materialAnisotropic = f.CreateSampler(new GpuSamplerDescription(GpuSamplerFilter.Anisotropic,
                    GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, maximumAnisotropy: 16));
                device.WaitForIdle();
            }

            /// <summary>Level <paramref name="level"/>: its hue at a brightness from one half to one that changes
            /// from texel to texel, so bilinear filtering has something to weigh.</summary>
            static byte[] Band(uint level, uint size)
            {
                var px = new byte[size * size * 4];
                (bool r, bool g, bool b) = Hues[level];
                for (uint y = 0; y < size; y++)
                    for (uint x = 0; x < size; x++)
                    {
                        byte v = (byte)(128 + ((x * 7 + y * 13) & 15) * 127 / 15);
                        uint i = (y * size + x) * 4;
                        px[i] = r ? v : (byte)0;
                        px[i + 1] = g ? v : (byte)0;
                        px[i + 2] = b ? v : (byte)0;
                        px[i + 3] = 255;
                    }
                return px;
            }

            IGpuSampler Sampler(Path path, SamplerKind kind) => kind switch
            {
                SamplerKind.Point => _gpu.GpuDevice.PointSampler,
                SamplerKind.Trilinear => _gpu.GpuDevice.LinearSampler,
                _ => path == Path.Model ? _materialAnisotropic : _anisotropic,
            };

            /// <summary>One fullscreen draw into a fresh <paramref name="size"/> square target, read back as RGBA8.
            /// A biased program reads <c>Params</c> as the frame block carries it: z the bias in levels and w
            /// <c>exp2(bias) - 1</c>.</summary>
            public byte[] Draw(Path path, bool biased, SamplerKind kind, uint size, bool field, float bias, string expectedVariant)
            {
                IGpuDevice device = _gpu.GpuDevice;
                IGpuResourceFactory f = device.Factory;
                device.UpdateBuffer(_params, 0, new Vector4(0f, 0f, bias, MathF.Pow(2f, bias) - 1f));

                var elements = new List<GpuResourceLayoutElement>();
                if (biased)
                    elements.Add(new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer,
                        GpuShaderStages.Fragment));
                elements.Add(new GpuResourceLayoutElement("Albedo", GpuResourceKind.TextureReadOnly,
                    GpuShaderStages.Fragment));
                elements.Add(new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment));
                var resources = new List<IGpuBindableResource>();
                if (biased) resources.Add(_params);
                resources.Add(_texture);
                resources.Add(Sampler(path, kind));

                using IGpuTexture target = f.CreateTexture(GpuTextureDescription.Texture2D(
                    size, size, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                using IGpuFramebuffer framebuffer = f.CreateFramebuffer(null, target);
                using IGpuResourceLayout layout = f.CreateResourceLayout(
                    new GpuResourceLayoutDescription(elements.ToArray()));
                using IGpuResourceSet set = f.CreateResourceSet(
                    new GpuResourceSetDescription(layout, resources.ToArray()));
                string variant = (path == Path.Model ? "model-" : "ground-")
                    + (field ? biased ? "field" : "field-unbiased" : "band");
                var program = Bundle.Value.Get("landing12Graphics.material-mip-bias", variant);
                using IGpuShaderSet shaders = ObservedGraphicsShaderSet.Create(f, program, out var actual);
                Assert.Equal(("landing12Graphics.material-mip-bias", expectedVariant), actual);
                using IGpuPipeline pipeline = f.CreateGraphicsPipeline(new GpuPipelineDescription
                {
                    BlendFactor = Vector4.Zero,
                    BlendAttachments = [GpuBlendAttachment.OverrideBlend],
                    DepthStencil = GpuDepthStencilState.Disabled,
                    Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid,
                        GpuFrontFace.Clockwise, depthClipEnabled: false, scissorTestEnabled: false),
                    Topology = GpuPrimitiveTopology.TriangleList,
                    ResourceLayouts = [layout],
                    ShaderSet = shaders,
                    VertexLayouts = new List<GpuVertexLayoutDescription>(),
                    Outputs = framebuffer.Outputs,
                });

                using (IGpuCommandList commands = f.CreateCommandList())
                {
                    commands.Begin();
                    commands.SetFramebuffer(framebuffer);
                    commands.ClearColorTarget(0, Color.Black);
                    commands.SetPipeline(pipeline);
                    commands.SetGraphicsResourceSet(0, set);
                    commands.Draw(3);
                    commands.End();
                    device.Submit(commands);
                    device.WaitForIdle();
                }
                Assert.Null(device.Diagnostics.DeviceLossReason);
                return GpuReadback.ToRgba(device, target, (int)size, (int)size);
            }

            public void Dispose()
            {
                _gpu.GpuDevice.WaitForIdle();
                _materialAnisotropic.Dispose();
                _anisotropic.Dispose();
                _params.Dispose();
                _texture.Dispose();
                _gpu.Dispose();
            }
        }
    }
}
