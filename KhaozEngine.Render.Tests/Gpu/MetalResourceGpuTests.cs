using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// ROW 6's RESOURCES ON REAL HARDWARE: buffers, textures, samplers, the device-level uploads, the setup
    /// command buffer of M-M9 and <c>Map</c> with the read drain of M-C6.
    ///
    /// <para><b>WHAT ONLY A DEVICE CAN SETTLE, and it is the half the policy tests deliberately cannot reach.</b>
    /// Every creation decision is a pure function checked device-free in <c>MetalResourcePolicyTests</c> and
    /// <c>MetalStagingLayoutTableTests</c>. What is left is whether METAL ACCEPTS what those functions produce,
    /// which is a question about a driver: a wrong selector is an unrecognised-selector abort, a wrong
    /// <c>objc_msgSend</c> prototype is a memory corruption, and a wrong descriptor field is a nil texture. None
    /// of those is visible without hardware.</para>
    ///
    /// <para><b>TWO ROWS ASSERT BYTES AND ONE ASSERTS ACCEPTANCE, and the difference is stated rather than
    /// smoothed over.</b> The buffer round trip and the staging-texture round trip read their own writes back
    /// through <c>Map</c>, so they check the pointer, the software layout arithmetic and the strided copy against
    /// real memory. The PRIVATE-texture upload cannot be read back at all from this row: a Private texture has no
    /// CPU pointer and the reverse copy is the command list's
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/580). So its assertion is that the command buffer
    /// carrying the blit COMPLETED with no error, read off THAT buffer through
    /// <c>MetalSetupCommands.LastCommittedFault</c> after the drain, which is the same bar row 1's spike used for
    /// every shape whose value it could not observe, and it is exactly what catches the one new ABI shape this
    /// row adds. The pixel proof arrives with that row's readback.</para>
    ///
    /// <para><b>THE STRONGER EVIDENCE IS THE DEBUG LAYER, and it is a RUN rather than an assertion.</b> A
    /// completed command buffer says the driver did not fault on the copy. It does not say the copy was LEGAL:
    /// API validation is what checks the region against the destination, the storage modes against the operation
    /// and the encoder against its buffer. So this class is run under
    /// <c>MTL_DEBUG_LAYER=1 MTL_DEBUG_LAYER_ERROR_MODE=assert MTL_DEBUG_LAYER_WARNING_MODE=assert</c>, where
    /// validation turns any complaint into an abort rather than a log line nobody reads, and every row passes.
    /// That is what makes the blit legal rather than merely accepted, and it is the same two-tier idea the Vulkan
    /// leg is already gated on (see <c>docs/CROSS-PLATFORM.md</c>). It is not on by default because the variables
    /// have to be set before the process starts.</para>
    ///
    /// <para><b>TWO ROWS OF THE WIDER METAL SET DO NOT SURVIVE THAT RUN, AND NEITHER IS ON THIS PATH</b>, which
    /// is worth writing down so the next reader does not conclude the backend fails validation.
    /// <c>MetalInteropSpikeTests</c> aborts on <c>setVertexBufferOffset:attributeStride:atIndex:</c> recorded on
    /// an encoder with no pipeline bound, which validation reports as an unused binding and which is exactly what
    /// a self-contained ABI measurement looks like. <c>MetalValidationReaderTests</c> fails because it is the
    /// test that READS those variables and the run has just set them.</para>
    ///
    /// <para>In <c>NativeDeviceLifecycle</c> because it creates and tears down real devices, which is the
    /// collection that keeps a second live-device backend from taking a leg from 17 minutes to 49.</para>
    /// </summary>
    [Collection("NativeDeviceLifecycle")]
    public sealed class MetalResourceGpuTests
    {
        readonly ITestOutputHelper _output;

        public MetalResourceGpuTests(ITestOutputHelper output) => _output = output;

        /// <summary>
        /// A buffer of every usage the engine creates is accepted, reports the size the CALLER asked for rather
        /// than the rounded allocation, and disposes cleanly.
        /// </summary>
        [GpuFact]
        public void Buffers_OfEveryUsageTheEngineCreates_AreAccepted()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            foreach (GpuBufferUsage usage in new[]
            {
                GpuBufferUsage.VertexBuffer, GpuBufferUsage.IndexBuffer, GpuBufferUsage.UniformBuffer,
                GpuBufferUsage.UniformBuffer | GpuBufferUsage.Dynamic,
                GpuBufferUsage.StructuredBufferReadOnly, GpuBufferUsage.StructuredBufferReadWrite,
                GpuBufferUsage.Staging,
            })
            {
                // 254 rather than 256, so the four-byte rounding is exercised on a real allocation rather than
                // only in the policy test: the buffer is allocated at 256 and still reports 254.
                using IGpuBuffer buffer = device.Factory.CreateBuffer(new GpuBufferDescription(254, usage));
                Assert.Equal(254u, buffer.SizeInBytes);
            }
        }

        /// <summary>
        /// M-M6's SECOND creation-time invariant against a real device, because a refusal that only exists in a
        /// policy type is a refusal a factory can forget to call. Both Veldrid backends accepted this combination,
        /// so it is a documented backend-divergent creation failure and the message has to say so.
        /// </summary>
        [GpuFact]
        public void AUniformBufferThatIsAlsoStructured_IsRefusedByTheFactory()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            GpuBufferUsageArgumentException thrown = Assert.Throws<GpuBufferUsageArgumentException>(() => device.Factory.CreateBuffer(
                new GpuBufferDescription(256,
                    GpuBufferUsage.UniformBuffer | GpuBufferUsage.StructuredBufferReadOnly)));

            Assert.Equal(GpuBufferUsageRefusal.UniformBindingCombination, thrown.Reason);
            Assert.Equal("usage", thrown.ParamName);
            Assert.Equal(GpuBufferUsage.UniformBuffer | GpuBufferUsage.StructuredBufferReadOnly, thrown.Usage);
        }

        /// <summary>
        /// THE BUFFER ROUND TRIP, with real bytes. A device-level <c>UpdateBuffer</c> is a plain <c>memcpy</c>
        /// into Shared <c>contents()</c> on this backend, and <c>Map</c> hands back that same pointer, so this
        /// checks the pointer was taken correctly at creation and that the offset arithmetic is right.
        /// </summary>
        [GpuFact]
        public void ABufferWrittenAtAnOffset_ReadsBackThroughMap()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuBuffer buffer = device.Factory.CreateBuffer(
                new GpuBufferDescription(64, GpuBufferUsage.Staging));

            var written = new byte[16];
            for (int i = 0; i < written.Length; i++) written[i] = (byte)(i + 1);

            device.UpdateBuffer(buffer, 8, written);

            MappedData mapped = device.Map(buffer, GpuMapMode.Read);
            try
            {
                Assert.Equal(64u, mapped.SizeInBytes);
                Assert.NotEqual(IntPtr.Zero, mapped.Data);

                byte[] read = ReadBytes(mapped.Data, 8, written.Length);
                Assert.Equal(written, read);
            }
            finally
            {
                device.Unmap(buffer);
            }
        }

        /// <summary>A write past the end is refused by name rather than corrupting whatever the driver put after
        /// the allocation, which is what the incumbent's unguarded copy does.</summary>
        [GpuFact]
        public void ABufferWritePastTheEnd_IsRefused()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuBuffer buffer = device.Factory.CreateBuffer(
                new GpuBufferDescription(16, GpuBufferUsage.VertexBuffer));

            GpuBufferTransferRangeException thrown = Assert.Throws<GpuBufferTransferRangeException>(
                () => device.UpdateBuffer(buffer, 8, new byte[16]));

            Assert.Equal(GpuBufferTransferRefusal.WindowOutsideBuffer, thrown.Reason);
            Assert.Equal("writeBytes", thrown.ParamName);
            Assert.Equal(16u, thrown.ActualValue);
            Assert.Equal(8u, thrown.OffsetBytes);
            Assert.Equal(16u, thrown.SizeBytes);
            Assert.Equal(16u, thrown.BufferBytes);
        }

        /// <summary>
        /// Every texture shape the engine creates is accepted by a real device, which is what checks the
        /// descriptor's field writes and the format map against the driver rather than against a table. The
        /// depth format is <see cref="GpuPixelFormat.D32FloatS8UInt"/> and not
        /// <see cref="GpuPixelFormat.D24UNormS8UInt"/> deliberately: Apple silicon has no
        /// <c>Depth24Unorm_Stencil8</c> at all, which is a fact about the device and not about the map.
        /// </summary>
        [GpuFact]
        public void Textures_OfEveryShapeTheEngineCreates_AreAccepted()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            GpuTextureDescription[] shapes =
            [
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.B8G8R8A8UNorm,
                    GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R16G16B16A16Float,
                    GpuTextureUsage.RenderTarget),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R16G16Float, GpuTextureUsage.RenderTarget),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R8UNorm, GpuTextureUsage.Sampled),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R32Float,
                    GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget),
                // The SAME seam format as a DEPTH target, which is the one row of the format map whose answer
                // depends on the usage rather than on the format.
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R32Float, GpuTextureUsage.DepthStencil),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.D32FloatS8UInt,
                    GpuTextureUsage.DepthStencil),
                new GpuTextureDescription(64, 64, GpuPixelFormat.R8G8B8A8UNorm,
                    GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps, mipLevels: 7),
                GpuTextureDescription.Texture2DArray(32, 32, GpuPixelFormat.R8G8B8A8UNorm,
                    GpuTextureUsage.Sampled, arrayLayers: 4, mipLevels: 3),
                new GpuTextureDescription(32, 32, GpuPixelFormat.R8G8B8A8UNorm,
                    GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap, arrayLayers: 1),
                GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging),
            ];

            foreach (GpuTextureDescription shape in shapes)
            {
                using IGpuTexture texture = device.Factory.CreateTexture(shape);

                Assert.Equal(shape.Width, texture.Width);
                Assert.Equal(shape.Height, texture.Height);
                Assert.Equal(shape.MipLevels, texture.MipLevels);
                Assert.Equal(shape.Format, texture.Format);
            }
        }

        [GpuFact]
        public void SampledStorageTextureKeepsItsDeclaredShape()
        {
            if (!Available()) return;
            using IGpuDevice device = CreateHeadless();
            var description = GpuTextureDescription.Texture2D(64, 64, GpuPixelFormat.R8G8B8A8UNorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.Storage);
            using IGpuTexture texture = device.Factory.CreateTexture(description);
            Assert.Equal((description.Width, description.Height, description.MipLevels, description.Format),
                (texture.Width, texture.Height, texture.MipLevels, texture.Format));
        }

        /// <summary>
        /// THE STAGING ROUND TRIP, which is the arithmetic the goldens depend on, checked against real memory
        /// rather than against the table. It writes a sub-rectangle at a non-zero origin so the destination row
        /// pitch and the column offset both have to be right, and reads back through <c>Map</c>, whose reported
        /// row pitch is what a golden de-strides with.
        /// </summary>
        [GpuFact]
        public void AStagingTexture_TakesAStridedUpload_AndReadsBackThroughMap()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuTexture staging = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));

            // A 2x2 rectangle at (1, 1), tightly packed: four texels of four bytes.
            var payload = new byte[2 * 2 * 4];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(0x10 + i);

            device.UpdateTexture(staging, payload, 1, 1, 2, 2);

            MappedData mapped = device.Map(staging, GpuMapMode.Read);
            try
            {
                Assert.Equal(32u, mapped.RowPitch);
                Assert.Equal(32u * 4, mapped.SizeInBytes);

                // Row 1 of the destination, four bytes in, is the payload's first row. Row 2 is its second.
                Assert.Equal(payload[..8], ReadBytes(mapped.Data, (32 * 1) + 4, 8));
                Assert.Equal(payload[8..], ReadBytes(mapped.Data, (32 * 2) + 4, 8));

                // And the texel to the left of the written rectangle is untouched, which is what says the
                // column offset was applied rather than the row simply starting at zero.
                Assert.Equal(new byte[4], ReadBytes(mapped.Data, 32 * 1, 4));
            }
            finally
            {
                device.Unmap(staging);
            }
        }

        /// <summary>
        /// A MIPPED, LAYERED staging texture maps SUBRESOURCE 0 and reports mip 0's pitch and size, which is the
        /// incumbent's own default overload behaviour and what every golden readback uses.
        /// </summary>
        [GpuFact]
        public void AMippedLayeredStagingTexture_MapsSubresourceZero()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuTexture staging = device.Factory.CreateTexture(
                new GpuTextureDescription(16, 16, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging,
                    mipLevels: 3, arrayLayers: 2));

            MappedData mapped = device.Map(staging, GpuMapMode.Read);
            try
            {
                Assert.Equal(64u, mapped.RowPitch);
                Assert.Equal(64u * 16, mapped.SizeInBytes);
            }
            finally
            {
                device.Unmap(staging);
            }
        }

        /// <summary>
        /// A REGION PAST THE DESTINATION'S EDGE IS REFUSED ON BOTH UPLOAD PATHS, and this row is the staging one,
        /// which needs a device because a staging texture IS a real <c>MTLBuffer</c> with a real base pointer.
        /// The payload is exactly the right length for the region every time, so the length check has nothing to
        /// say and only the region check can refuse. Without it the strided copy would write past the subresource
        /// into whatever follows it, with no driver in the path to notice.
        /// <para>
        /// The Private path's own refusal is pinned device-free in <c>MetalSetupBatchTests</c>, and the shared
        /// arithmetic both paths call is pinned in <c>MetalResourcePolicyTests</c>.
        /// </para>
        /// </summary>
        [GpuFact]
        public void AStagingUploadPastTheEdge_IsRefusedOnBothAxes()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuTexture staging = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(16, 16, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));

            var payload = new byte[8 * 8 * 4];

            // In range, so the refusals below are about the region and not about the texture.
            device.UpdateTexture(staging, payload, 8, 8, 8, 8);

            Assert.Throws<ArgumentOutOfRangeException>(() => device.UpdateTexture(staging, payload, 9, 8, 8, 8));
            Assert.Throws<ArgumentOutOfRangeException>(() => device.UpdateTexture(staging, payload, 8, 9, 8, 8));
        }

        /// <summary>Mapping a texture that is not a staging texture is refused with the reason, because a Private
        /// texture has no CPU-visible memory at all and a null pointer would be discovered somewhere else.</summary>
        [GpuFact]
        public void MappingANonStagingTexture_IsRefused()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuTexture texture = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));

            GpuStagingMapArgumentException thrown = Assert.Throws<GpuStagingMapArgumentException>(
                () => device.Map(texture, GpuMapMode.Read));

            Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, thrown.Reason);
            Assert.Equal("staging", thrown.ParamName);
            Assert.Equal(GpuBackendKind.MetalNative, thrown.Backend);
            Assert.Equal("texture", thrown.ResourceKind);
            Assert.Equal(GpuTextureUsage.Staging, thrown.RequiredTextureUsage);
        }

        /// <summary>
        /// M-M9's SETUP COMMAND BUFFER, and the one new ABI shape this row adds.
        ///
        /// <para><b>THE ASSERTION IS ACCEPTANCE RATHER THAN BYTES, and the class summary says why.</b> The
        /// destination is Private and the reverse copy belongs to the draw-and-copy row, so what is checked here
        /// is that a real device took the eleven-argument
        /// <c>copyFromBuffer:...toTexture:destinationSlice:destinationLevel:destinationOrigin:</c> whose last
        /// three arguments cross on the stack, and that the command buffer carrying it completed with no error.
        /// A wrong prototype presents as a crash or a validation failure rather than as a wrong pixel.</para>
        ///
        /// <para><b>THE OUTCOME IS READ OFF THE BATCH THAT CARRIED THE BLIT.</b> Not off a fresh buffer and not
        /// off the absence of a crash: <c>LastCommittedFault</c> messages the very <c>MTLCommandBuffer</c> the
        /// eight uploads were encoded into, after the drain has waited for it. Without that reading this row
        /// would assert only that the process survived, since the completion handler attached at
        /// <c>BeginBatch</c> stays inert until the command-list row registers the queue with it and
        /// <c>WaitForIdle</c>'s own fault comes from the drain's separate empty buffer.</para>
        ///
        /// <para><b>AND THE RATIO IS THE POINT OF THE DECISION.</b> Eight uploads produce ONE committed batch,
        /// where the incumbent issued one whole queue submit per call. The counters are read before and after the
        /// flush so the claim is a measurement rather than a description.</para>
        /// </summary>
        [GpuFact]
        public void EightDeviceLevelTextureUploads_ShareOneSetupCommandBuffer()
        {
            if (!Available()) return;

            using IGpuDevice device = new MetalBackendProvider().CreateHeadless().Device;
            var metal = (MetalGpuDevice)device;

            using IGpuTexture target = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(16, 16, GpuPixelFormat.R8G8B8A8UNorm,
                    GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));

            var payload = new byte[4 * 4 * 4];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)i;

            for (uint i = 0; i < 8; i++) device.UpdateTexture(target, payload, i, 0, 4, 4);

            Assert.Equal(8, metal.Setup.AppendCount);
            Assert.Equal(0, metal.Setup.FlushCount);
            Assert.True(metal.Setup.HasPendingWork);

            // Nothing has been committed yet, so there is no outcome to read. The null is the assertion that the
            // reading below comes from a real commit rather than from a default-shaped struct.
            Assert.Null(metal.Setup.LastCommittedFault());

            // WaitForIdle flushes and then drains, which is the read-path half of M-M9 through the explicit
            // drain rather than through Map.
            device.WaitForIdle();

            Assert.Equal(1, metal.Setup.FlushCount);
            Assert.False(metal.Setup.HasPendingWork);

            MetalCommandBufferFault? outcome = metal.Setup.LastCommittedFault();
            Assert.NotNull(outcome);
            Assert.Equal(MTLCommandBufferStatus.Completed, outcome.Value.Status);
            Assert.Equal(MTLCommandBufferError.None, outcome.Value.Code);
            Assert.Equal("", outcome.Value.Description);
            Assert.False(outcome.Value.IsFailure);

            _output.WriteLine($"{metal.Setup.AppendCount} uploads in {metal.Setup.FlushCount} committed batches, "
                + $"which finished at {outcome.Value.Status} with error {outcome.Value.Code}");
        }

        /// <summary>
        /// A PRIVATE-texture upload followed immediately by a <c>Map</c> of an unrelated staging texture must not
        /// hang or fail, which is the read-path flush of M-M9 exercised through <c>Map</c> rather than through
        /// <c>WaitForIdle</c>. The claim being checked is that <c>Map</c> commits the pending batch BEFORE it
        /// drains, because a drain that ran first would wait for everything except the upload just made.
        /// </summary>
        [GpuFact]
        public void MapFlushesThePendingSetupBatchBeforeItDrains()
        {
            if (!Available()) return;

            using IGpuDevice device = new MetalBackendProvider().CreateHeadless().Device;
            var metal = (MetalGpuDevice)device;

            using IGpuTexture target = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            using IGpuTexture staging = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));

            device.UpdateTexture(target, new byte[8 * 8 * 4], 0, 0, 8, 8);
            Assert.True(metal.Setup.HasPendingWork);

            MappedData mapped = device.Map(staging, GpuMapMode.Read);
            device.Unmap(staging);

            Assert.NotEqual(IntPtr.Zero, mapped.Data);
            Assert.False(metal.Setup.HasPendingWork);
            Assert.Equal(1, metal.Setup.FlushCount);
        }

        /// <summary>
        /// The shared sampler pair exists on a real device and is the SAME object each time it is asked for, which
        /// is what says the device owns it rather than creating one per read. Creating a sampler per property
        /// read would leak one per bind under a frame loop.
        /// </summary>
        [GpuFact]
        public void TheSharedSamplerPair_IsCreatedOnceAndOwnedByTheDevice()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            Assert.NotNull(device.PointSampler);
            Assert.NotNull(device.LinearSampler);
            Assert.Same(device.PointSampler, device.PointSampler);
            Assert.Same(device.LinearSampler, device.LinearSampler);
            Assert.NotSame(device.PointSampler, device.LinearSampler);
        }

        /// <summary>
        /// Every sampler description the engine builds is accepted, including the anisotropic one whose maximum
        /// anisotropy rides a separate field from its filters.
        ///
        /// <para><b>TWO ARMS, CHOSEN BY THE DEVICE AND NOT BY A SKIP.</b> Border colours are a
        /// <c>MTLGPUFamilyMac2</c> feature and not every Metal device has them, so the BORDER row's correct
        /// outcome differs by machine: accepted on a Mac GPU, refused by name on one that answers no. Both arms
        /// assert, because a skip here would be indistinguishable from the row never running and the leg's gate 2
        /// counts skips. The arm is logged so a CI reading says which machine ran which.</para>
        ///
        /// <para><b>THIS ROW IS WHY THE LEG EXISTS.</b> Its first hosted run on <c>macos-26</c> aborted the test
        /// host under the armed debug layer, on the Border row, against the Apple Paravirtual device, after 5907
        /// rows of the same assembly had passed. A device difference no local run can produce is exactly the class
        /// of finding a second machine is for.</para>
        /// </summary>
        [GpuFact]
        public void Samplers_OfEveryDescriptionTheEngineBuilds_AreAccepted()
        {
            if (!Available()) return;

            using IGpuDevice device = new MetalBackendProvider().CreateHeadless().Device;
            var metal = (MetalGpuDevice)device;

            var bordered = new GpuSamplerDescription(GpuSamplerFilter.MinLinearMagLinearMipLinear,
                GpuSamplerAddress.Border, GpuSamplerAddress.Mirror, GpuSamplerAddress.Clamp);

            // ACCEPTED WHATEVER THE DEVICE ANSWERS. Not one of these borders on any axis, so none of them reaches
            // the border-colour question and the shared WRAP pair the device already built is in the same class.
            GpuSamplerDescription[] descriptions =
            [
                GpuSamplerDescription.Point,
                GpuSamplerDescription.Linear,
                new(GpuSamplerFilter.Anisotropic, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap,
                    GpuSamplerAddress.Wrap, maximumAnisotropy: 16),
                // A non-zero LOD bias, which Metal's sampler has no field for at all. It must be accepted and
                // dropped rather than refused: SamplerLodBias is false on this backend and on the incumbent.
                new(GpuSamplerFilter.MinLinearMagLinearMipLinear, mipLodBias: 2),
            ];

            foreach (GpuSamplerDescription description in descriptions)
            {
                using IGpuSampler sampler = device.Factory.CreateSampler(description);
                Assert.NotNull(sampler);
            }

            if (metal.SupportsBorderColor)
            {
                _output.WriteLine("accept arm: this device supports sampler border colours (MTLGPUFamilyMac2), "
                    + "so the Border description is created like any other.");

                using IGpuSampler border = device.Factory.CreateSampler(bordered);
                Assert.NotNull(border);
                return;
            }

            _output.WriteLine("refusal arm: this device does not support sampler border colours, so the Border "
                + "description is refused by name rather than aborting the process under the debug layer.");

            string refusal = Refusal(() => device.Factory.CreateSampler(bordered));
            _output.WriteLine(refusal);

            Assert.Contains("MTLGPUFamilyMac2", refusal, StringComparison.Ordinal);
            Assert.Contains("GpuSamplerAddress.Border", refusal, StringComparison.Ordinal);

            // AND THE REFUSAL IS THE ONLY THING THAT CHANGES on such a device: the shared pair is still there, so
            // a machine without border colours has lost a sampler mode rather than a device.
            Assert.NotNull(device.PointSampler);
            Assert.NotNull(device.LinearSampler);
        }

        /// <summary>
        /// A fence comes from the factory, is unsignalled before anything submits, and survives a reset. The
        /// SIGNALLING half is driven by <c>MetalCommandListGpuTests</c> through a real submit and by
        /// <c>MetalTimelineGpuTests</c> against the timeline directly.
        /// </summary>
        [GpuFact]
        public void AFenceComesFromTheFactory_AndIsUnsignalledBeforeAnythingSubmits()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            using IGpuFence fence = device.Factory.CreateFence();

            Assert.False(fence.Signaled);
            fence.Reset();
            Assert.False(fence.Signaled);
        }

        /// <summary>
        /// MANY RESOURCES CREATED AND DESTROYED IN SEQUENCE, because a leaked <c>MTLBuffer</c> or a released
        /// descriptor that was never released shows up as a slow crawl rather than as a failure. This is the
        /// cheapest place to notice an ownership mistake in the +1 handling.
        /// </summary>
        [GpuFact]
        public void ManyResourcesInSequence_CreateAndTearDownCleanly()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();

            for (int i = 0; i < 64; i++)
            {
                using IGpuBuffer buffer = device.Factory.CreateBuffer(
                    new GpuBufferDescription(1024, GpuBufferUsage.VertexBuffer));
                using IGpuTexture texture = device.Factory.CreateTexture(
                    GpuTextureDescription.Texture2D(32, 32, GpuPixelFormat.R8G8B8A8UNorm,
                        GpuTextureUsage.Sampled));
                using IGpuSampler sampler = device.Factory.CreateSampler(GpuSamplerDescription.Linear);

                Assert.Equal(1024u, buffer.SizeInBytes);
            }
        }

        /// <summary>
        /// Disposing a resource AFTER its device is not a crash, which is the teardown order every consumer hits
        /// and the reason every wrapper carries the liveness token (M-F6).
        /// </summary>
        [GpuFact]
        public void AResourceDisposedAfterItsDevice_IsASafeNoOp()
        {
            if (!Available()) return;

            IGpuDevice device = CreateHeadless();
            IGpuBuffer buffer = device.Factory.CreateBuffer(
                new GpuBufferDescription(64, GpuBufferUsage.VertexBuffer));
            IGpuTexture texture = device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            IGpuSampler sampler = device.Factory.CreateSampler(GpuSamplerDescription.Point);

            device.Dispose();

            buffer.Dispose();
            texture.Dispose();
            sampler.Dispose();
        }

        /// <summary>
        /// EVERY DEVICE ENTRY POINT THAT TAKES A RESOURCE REFUSES ANOTHER DEVICE'S, which needs two real devices
        /// and is therefore here rather than in the policy tests.
        ///
        /// <para><b>ON THIS MACHINE THE TWO DEVICES SHARE ONE <c>MTLDevice</c>, and that is the point.</b> Apple
        /// silicon reports a single <c>MTLDevice</c> for the process, so a check that compared handles would
        /// accept every line below. The identity is the per-device liveness token, so it refuses here as it would
        /// on a Mac with two GPUs, where the same mistake is an illegal cross-device copy instead of a teardown
        /// that releases what the other device is still using.</para>
        /// </summary>
        [GpuFact]
        public void EveryEntryPointTakingAResource_RefusesAnotherDevices()
        {
            if (!Available()) return;

            using IGpuDevice first = CreateHeadless();
            using IGpuDevice second = CreateHeadless();

            using IGpuTexture texture = first.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            using IGpuTexture staging = first.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(8, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
            using IGpuBuffer buffer = first.Factory.CreateBuffer(
                new GpuBufferDescription(64, GpuBufferUsage.Staging));

            var payload = new byte[8 * 8 * 4];

            Assert.Throws<GpuResourceOwnershipArgumentException>(() => second.UpdateTexture(texture, payload, 0, 0, 8, 8));
            Assert.Throws<GpuResourceOwnershipArgumentException>(() => second.UpdateBuffer(buffer, 0, new byte[16]));
            Assert.Throws<GpuResourceOwnershipArgumentException>(() => second.Map(staging, GpuMapMode.Read));
            Assert.Throws<GpuResourceOwnershipArgumentException>(() => second.Map(buffer, GpuMapMode.Read));

            // And the same calls on the device that created them still work, so the rule is about identity rather
            // than about having broken the entry points.
            first.UpdateTexture(texture, payload, 0, 0, 8, 8);
            first.UpdateBuffer(buffer, 0, new byte[16]);

            MappedData mapped = first.Map(staging, GpuMapMode.Read);
            Assert.NotEqual(IntPtr.Zero, mapped.Data);
            first.Unmap(staging);
        }

        [GpuFact]
        public void GraphicsFactoryMembersAreLive()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            IGpuResourceFactory factory = device.Factory;

            // ROW 6's FOUR PLAIN RESOURCES, created rather than probed. There is no refusal to read off a member
            // that works on a valid description, so the creation IS the assertion.
            using (IGpuBuffer buffer = factory.CreateBuffer(
                new GpuBufferDescription(64, GpuBufferUsage.VertexBuffer))) Assert.NotNull(buffer);

            using IGpuTexture colour = factory.CreateTexture(GpuTextureDescription.Texture2D(
                16, 16, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));

            using (IGpuSampler sampler = factory.CreateSampler(GpuSamplerDescription.Linear))
                Assert.NotNull(sampler);

            using (IGpuFence fence = factory.CreateFence()) Assert.NotNull(fence);

            // ROW 7's LIST, named here rather than dropped for the reason the device's own ledger row gives: a
            // member silently removed from the list is a member nothing checks in either direction.
            using (IGpuCommandList list = factory.CreateCommandList()) Assert.NotNull(list);

            // ROW 10's LAYOUT AND SET, both of which touch nothing native. A layout with no elements is legal and
            // so is a set built over it, so both are creations too.
            using IGpuResourceLayout layout = factory.CreateResourceLayout(default);
            using (IGpuResourceSet set = factory.CreateResourceSet(new GpuResourceSetDescription(layout)))
                Assert.NotNull(set);

            // ROW 12's FRAMEBUFFER, created over the colour texture above and then driven into its own refusal.
            using (IGpuFramebuffer fb = factory.CreateFramebuffer(null, colour)) Assert.NotNull(fb);

            var missingGraphics = Assert.Throws<GpuResourceOwnershipArgumentException>(
                () => factory.CreateGraphicsPipeline(default));
            var noAttachments = Assert.Throws<GpuFramebufferException>(() => factory.CreateFramebuffer(null));
            Assert.Equal(GpuResourceOwnershipRefusal.MissingResource, missingGraphics.Reason);
            Assert.Equal(GpuFramebufferRefusal.NoAttachments, noAttachments.Reason);

            var program = GpuShaderBundle.FromAssembly(typeof(MetalResourceGpuTests).Assembly).Get("msaa-solid");
            using IGpuShaderSet shaders = factory.CreateShaders(program);
            shaders.EnsureCompilationReady();

            if (!MetalTestProvider.IsCandidate)
            {
                var malformed = Assert.Throws<ShaderValidationException>(() => factory.CreateShadersFromSpirv("", ""));
                Assert.Equal(ShaderValidationRefusal.FrontEndCompileFailed, malformed.Reason);
            }
        }

        [GpuFact]
        public void ComputeFactoryCreatesABundledShader()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var program = GpuShaderBundle.FromAssembly(typeof(MetalResourceGpuTests).Assembly).GetCompute("shared-scratch");
            using IGpuComputeShader shader = device.Factory.CreateComputeShader(program);
            Assert.Equal(program.ThreadGroupSizeX, shader.ThreadGroupSizeX);
            var missing = Assert.Throws<GpuResourceOwnershipArgumentException>(
                () => device.Factory.CreateComputePipeline(default));
            Assert.Equal(GpuResourceOwnershipRefusal.MissingResource, missing.Reason);
            if (!MetalTestProvider.IsCandidate)
            {
                var malformed = Assert.Throws<ShaderValidationException>(() => device.Factory.CreateComputeShaderFromSpirv(""));
                Assert.Equal(ShaderValidationRefusal.FrontEndCompileFailed, malformed.Reason);
            }
        }

        [GpuFact]
        public void WholeCopyRejectsMismatchedMipCountsBeforeReadback()
        {
            if (!Available()) return;

            using IGpuDevice device = CreateHeadless();
            var factory = device.Factory;
            using IGpuTexture source = factory.CreateTexture(new GpuTextureDescription(
                4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled, mipLevels: 2));
            using IGpuTexture staging = factory.CreateTexture(GpuTextureDescription.Texture2D(
                4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
            using IGpuCommandList commands = factory.CreateCommandList();
            commands.Begin();
            var failure = Assert.Throws<GpuTextureTransferArgumentException>(() => commands.CopyTexture(source, staging));
            Assert.Equal(GpuTextureTransferRefusal.TextureShapeMismatch, failure.Reason);
            Assert.Equal(source.MipLevels, failure.SourceMipLevels);
            Assert.Equal(staging.MipLevels, failure.DestinationMipLevels);
            commands.End();
        }

        static IGpuDevice CreateHeadless() => MetalTestProvider.CreateHeadless();

        static string Refusal(Func<object> call) => Assert.ThrowsAny<Exception>(() => call()).Message;

        static byte[] ReadBytes(IntPtr basePointer, int offset, int count)
        {
            var bytes = new byte[count];
            Marshal.Copy(basePointer + offset, bytes, 0, count);
            return bytes;
        }

        // [SupportedOSPlatformGuard] rather than an inline check at every call site, the same mechanism
        // MetalDeviceLifecycleTests uses: the first thing this asks is that guard, so a true answer really does
        // imply macOS. Dormant off macOS rather than skipped, which is phase 3's row-19 lesson.
        [SupportedOSPlatformGuard("macos")]
        bool Available()
        {
            if (!KhaozEngineMetal.IsPlatformSupported)
            {
                // KE_METAL_REQUIRED=1 turns this into a throw on the leg that declared a device mandatory.
                MetalDormancy.ThrowIfRequired("this is not macOS at all");
                _output.WriteLine("dormant: not macOS, so there is no Metal device to create resources on.");
                return false;
            }

            string? missing = MetalSupportProbe.MissingRequirement();
            if (missing is null) return true;

            MetalDormancy.ThrowIfRequired(missing);
            _output.WriteLine("dormant: this machine cannot run the native Metal backend (" + missing + ").");
            return false;
        }
    }
}
