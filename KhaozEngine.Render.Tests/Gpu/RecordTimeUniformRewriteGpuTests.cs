using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Reads both draws after rewriting one uniform range in a single recording.</summary>
    [Collection("NativeDeviceLifecycle")]
    public sealed class RecordTimeUniformRewriteGpuTests
    {
        const uint Size = 4;

        // Only 0 and 1 appear, so an 8-bit readback compares exactly with no rounding to reason about, and the
        // two values are far enough apart that a partial write could not be mistaken for either.
        static readonly Vector4 FirstValue = new(1f, 0f, 0f, 1f);   // red
        static readonly Vector4 SecondValue = new(0f, 0f, 1f, 1f);  // blue

        readonly ITestOutputHelper _out;

        public RecordTimeUniformRewriteGpuTests(ITestOutputHelper output) => _out = output;

        [GpuFact]
        [Trait("Issue", "2079")]
        public void ARepeatedUniformWriteFollowsTheSelectedProvidersRecordingContract()
        {
            if (!MetalDormancy.NativeDeviceAvailable(_out)) return;

            bool knownFailure = false;
            using (GpuDeviceContext native = GpuDeviceContext.CreateHeadless(GpuBackendKind.MetalNative))
            {
                Assert.Equal(GpuBackendKind.MetalNative, native.Backend);
                (Color first, Color second) = Measure(native.GpuDevice);
                _out.WriteLine($"native Metal ({native.Capabilities.DeviceName}): {Describe(first, second)}");

                try
                {
                    Assert.Equal(Red, first);
                }
                catch (EqualException) when (!MetalTestProvider.IsCandidate && first == Blue && second == Blue)
                {
                    knownFailure = true;
                }
                Assert.Equal(Blue, second);
            }
            if (knownFailure)
                _out.WriteLine("KE_METAL_CONTRACT {\"kind\":\"known-failure\",\"issue\":2079}");
        }

        /// <summary>
        /// WRITE, DRAW, REWRITE THE SAME RANGE, DRAW, in ONE list, and return what each draw left behind. Written
        /// against the seam alone so the same body runs on both backends, which is what makes the two readings
        /// comparable.
        /// </summary>
        static (Color First, Color Second) Measure(IGpuDevice gd)
        {
            IGpuResourceFactory f = gd.Factory;

            using IGpuTexture firstTex = f.CreateTexture(GpuTextureDescription.Texture2D(
                Size, Size, GpuPixelFormat.R8G8B8A8UNorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using IGpuTexture secondTex = f.CreateTexture(GpuTextureDescription.Texture2D(
                Size, Size, GpuPixelFormat.R8G8B8A8UNorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using IGpuFramebuffer firstFb = f.CreateFramebuffer(null, firstTex);
            using IGpuFramebuffer secondFb = f.CreateFramebuffer(null, secondTex);

            using IGpuBuffer tint = f.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer));
            using IGpuBuffer vertices = f.CreateBuffer(
                new GpuBufferDescription(6 * sizeof(float), GpuBufferUsage.VertexBuffer));

            using IGpuResourceLayout layout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Tint", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
            using IGpuResourceSet set = f.CreateResourceSet(new GpuResourceSetDescription(layout, tint));

            var program = GpuShaderBundle.FromAssembly(typeof(RecordTimeUniformRewriteGpuTests).Assembly)
                .Get("uniform-rewrite");
            using IGpuShaderSet shaders = f.CreateShaders(program);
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
                VertexLayouts = new List<GpuVertexLayoutDescription>
                {
                    new(new GpuVertexElement("Pos", GpuVertexElementFormat.Float2)),
                },
                Outputs = firstFb.Outputs,
            });

            gd.UpdateBuffer(vertices, 0, FullScreenTriangle);

            Vector4 first = FirstValue;
            Vector4 second = SecondValue;
            using (IGpuCommandList cl = f.CreateCommandList())
            {
                cl.Begin();

                // WRITE A, then the draw that is supposed to read A.
                cl.UpdateBuffer(tint, 0, in first);
                cl.SetFramebuffer(firstFb);
                cl.ClearColorTarget(0, Color.Black);   // black = nothing drew, distinct from either value
                cl.SetPipeline(pipeline);
                cl.SetGraphicsResourceSet(0, set);
                cl.SetVertexBuffer(0, vertices);
                cl.Draw(3);

                // WRITE B OVER THE SAME 16 BYTES, then the draw that is supposed to read B.
                cl.UpdateBuffer(tint, 0, in second);
                cl.SetFramebuffer(secondFb);
                cl.ClearColorTarget(0, Color.Black);
                cl.SetPipeline(pipeline);
                cl.SetGraphicsResourceSet(0, set);
                cl.SetVertexBuffer(0, vertices);
                cl.Draw(3);

                cl.End();
                gd.Submit(cl);
            }

            gd.WaitForIdle();

            // A device that lost itself would read black and mean something else entirely, so the latch is
            // checked before either pixel is believed.
            Assert.Null(gd.Diagnostics.DeviceLossReason);

            return (Centre(gd, firstTex), Centre(gd, secondTex));
        }

        static Color Centre(IGpuDevice gd, IGpuTexture texture)
        {
            byte[] pixels = GpuReadback.ToRgba(gd, texture, (int)Size, (int)Size);
            int at = (((int)Size / 2) * (int)Size + ((int)Size / 2)) * 4;
            return new Color(pixels[at] / 255f, pixels[at + 1] / 255f, pixels[at + 2] / 255f,
                pixels[at + 3] / 255f);
        }

        static Color Red => new(1f, 0f, 0f, 1f);
        static Color Blue => new(0f, 0f, 1f, 1f);

        // WHAT THE PAIR MEANS, so a failure and the control both report a diagnosis rather than six floats.
        static string Describe(Color first, Color second)
        {
            string what = (first, second) switch
            {
                _ when first == Red && second == Blue =>
                    "ORDERED: each draw read the value written before it, so this backend sequences a record-time "
                    + "uniform write against the draws",
                _ when first == Blue && second == Blue =>
                    "COLLAPSED: both draws read the LAST write, which is the ring semantics #483 is about",
                _ when first == Red && second == Red =>
                    "the SECOND write never landed at all, which is neither outcome and means the probe is broken",
                _ => "an outcome none of the three predicted shapes covers",
            };

            return $"first draw ({first.R}, {first.G}, {first.B}), second draw ({second.R}, {second.G}, "
                + $"{second.B}) - {what}.";
        }

        // The full-screen triangle every fullscreen pass in this engine uses, in clip space, so one texel answers
        // for the whole draw.
        static ReadOnlySpan<float> FullScreenTriangle => [-1f, -1f, 3f, -1f, -1f, 3f];
    }
}
