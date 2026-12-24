using System;

namespace KhaozEngine.Gpu.Metal.Internal.ObjC
{
    /// <summary>
    /// <c>MTLPixelFormat</c>, an <c>NSUInteger</c> and therefore <c>ulong</c>. THE MEMBERS THIS ENGINE CAN NAME,
    /// and deliberately not the whole enum: <see cref="GpuPixelFormat"/> has nine members, the swapchain adds the
    /// sRGB pair of one of them, and a format nothing can ask for would be a row nothing can test.
    /// <para>
    /// THE NUMBERS ARE THE HEADER'S AND NOT A SEQUENCE. Metal's values are sparse, so an implicitly numbered enum
    /// here would be silently wrong for every member, which is the failure mode a hand-rolled interop layer dies
    /// of. Each is written out and each matches the incumbent's own transcription
    /// (<c>Veldrid.MetalBindings.MTLPixelFormat</c>), which is a second independent source for the same table.
    /// </para>
    /// <para>
    /// THE DEPTH READINGS ARE WHY <c>R32Float</c> APPEARS TWICE IN THE MAP RATHER THAN TWICE HERE. The seam's
    /// <see cref="GpuPixelFormat.R32Float"/> becomes <see cref="Depth32Float"/> when the texture declares depth
    /// usage and <see cref="R32Float"/> otherwise, which is the incumbent's own conditional and lives in
    /// <c>MetalFormats</c> where it can be tested.
    /// </para>
    /// </summary>
    internal enum MTLPixelFormat : ulong
    {
        /// <summary>Not a format.</summary>
        Invalid = 0,

        /// <summary><c>MTLPixelFormatR8Unorm</c>: the seam's single-channel byte format.</summary>
        R8Unorm = 10,

        /// <summary><c>MTLPixelFormatR32Float</c>: the linear-depth MRT attachment read as COLOUR.</summary>
        R32Float = 55,

        /// <summary><c>MTLPixelFormatRG16Float</c>: the screen-space distortion offset target.</summary>
        RG16Float = 65,

        /// <summary><c>MTLPixelFormatRGBA8Unorm</c>: the 2D and 3D colour-target format.</summary>
        RGBA8Unorm = 70,

        /// <summary><c>MTLPixelFormatBGRA8Unorm</c>: what the swapchain and every golden readback use, and the
        /// format the buffer-offset alignment question is asked about in <c>MetalDeviceRequirements</c>.</summary>
        BGRA8Unorm = 80,

        /// <summary><c>MTLPixelFormatBGRA8Unorm_sRGB</c>: the swapchain's other reading of the same layout, for the
        /// sRGB request row 15 honours. Declared here rather than there because a format enum with two homes is
        /// how a second copy of one starts.</summary>
        BGRA8UnormSrgb = 81,

        /// <summary><c>MTLPixelFormatRGBA16Float</c>: the HDR internal colour target.</summary>
        RGBA16Float = 115,
        /// <summary><c>MTLPixelFormatRGBA32Float</c>: four 32-bit float channels. Filterable only where the device
        /// reports <c>supports32BitFloatFiltering</c>.</summary>
        RGBA32Float = 125,

        /// <summary><c>MTLPixelFormatDepth32Float</c>: what <see cref="GpuPixelFormat.R32Float"/> becomes on a
        /// texture that declares depth usage.</summary>
        Depth32Float = 252,

        /// <summary><c>MTLPixelFormatDepth24Unorm_Stencil8</c>. Not supported on Apple silicon at all, which is a
        /// fact about the DEVICE rather than about this table: the incumbent mapped the same seam format to the same
        /// value and a texture asking for it fails at creation on both.</summary>
        Depth24UnormStencil8 = 255,

        /// <summary><c>MTLPixelFormatDepth32Float_Stencil8</c>: the 3D model pass's depth-stencil.</summary>
        Depth32FloatStencil8 = 260,
    }

    /// <summary>
    /// <c>MTLTextureType</c>, an <c>NSUInteger</c>. Contiguous from zero in the header, so the values are the
    /// declaration order, and the members are still written in full rather than left implicit so a later insertion
    /// cannot renumber the table silently.
    /// <para>
    /// THE 1D AND 3D MEMBERS ARE ABSENT BECAUSE THE SEAM HAS NO WAY TO ASK FOR THEM.
    /// <see cref="GpuTextureDescription"/> expresses 2D textures, 2D arrays and cubemaps and nothing else, and
    /// <c>MetalFormats.TextureTypeFor</c> covers exactly that.
    /// </para>
    /// </summary>
    internal enum MTLTextureType : ulong
    {
        /// <summary><c>MTLTextureType2D</c>.</summary>
        Type2D = 2,

        /// <summary><c>MTLTextureType2DArray</c>.</summary>
        Type2DArray = 3,

        /// <summary><c>MTLTextureType2DMultisample</c>, which an MSAA render target takes and which cannot also be
        /// an array through this seam.</summary>
        Type2DMultisample = 4,

        /// <summary><c>MTLTextureTypeCube</c>.</summary>
        TypeCube = 5,

        /// <summary><c>MTLTextureTypeCubeArray</c>.</summary>
        TypeCubeArray = 6,
    }

    /// <summary>
    /// <c>MTLTextureUsage</c>, an <c>NSUInteger</c> option set. What a texture declares it may be used for at
    /// CREATION, which Metal then enforces.
    /// <para>
    /// <see cref="Unknown"/> IS NOT "ANY" AND THE NAME INVITES READING IT THAT WAY. It is zero, meaning the
    /// texture declares no use at all, and it is the value <c>MTLFormats.VdToMTLTextureUsage</c> starts its
    /// accumulation from rather than a value anything ships with.
    /// </para>
    /// </summary>
    [Flags]
    internal enum MTLTextureUsage : ulong
    {
        /// <summary>No declared use. The accumulator's starting value, never a created texture's.</summary>
        Unknown = 0,

        /// <summary><c>MTLTextureUsageShaderRead</c>: sampled from a shader.</summary>
        ShaderRead = 1 << 0,

        /// <summary><c>MTLTextureUsageShaderWrite</c>: written from a compute shader, which is the seam's
        /// <see cref="GpuTextureUsage.Storage"/>.</summary>
        ShaderWrite = 1 << 1,

        /// <summary><c>MTLTextureUsageRenderTarget</c>: a colour OR depth attachment. Metal has one bit where the
        /// seam has two usages, which is why the incumbent's map ORs the same bit in from either.</summary>
        RenderTarget = 1 << 2,

        /// <summary><c>MTLTextureUsagePixelFormatView</c>: a view may reinterpret the format. Declared because the
        /// eager-view rule of M-M10 is the one place this backend creates a view at all, and a view that narrows
        /// nothing does not need it.</summary>
        PixelFormatView = 0x10,
    }

    /// <summary>
    /// <c>MTLStorageMode</c>, an <c>NSUInteger</c> and therefore <c>ulong</c>.
    /// <para>
    /// THE WIDTH IS EXACT RATHER THAN APPROXIMATE, and section 2.1 records this as one of the two enums the
    /// vendored bindings get wrong. A storage mode is a field of <c>MTLResourceOptions</c> below, which is an
    /// <c>NSUInteger</c> option set, so declaring either narrower would truncate the shifted value silently.
    /// </para>
    /// <para>
    /// DECISION M-M2 USES EXACTLY TWO OF THESE. Every buffer is <see cref="Shared"/>, reproducing the incumbent,
    /// which on unified memory means a stable <c>contents()</c> pointer both sides address. Every non-staging
    /// texture is <see cref="Private"/>, also reproducing the incumbent, and a staging texture is not a texture at
    /// all but a <see cref="Shared"/> buffer (M-C5). <c>Managed</c> is the discrete-Intel-Mac answer and is a
    /// follow-up with a named trigger rather than code, so it is absent here rather than declared and unused.
    /// </para>
    /// </summary>
    internal enum MTLStorageMode : ulong
    {
        /// <summary><c>MTLStorageModeShared</c>: one allocation both the CPU and the GPU address. Zero, which is
        /// why the incumbent's <c>newBufferWithLength:options:0</c> is a Shared buffer without saying so.</summary>
        Shared = 0,

        /// <summary><c>MTLStorageModePrivate</c>: GPU-only, with no CPU-visible pointer at all. Every texture this
        /// backend creates (M-M2).</summary>
        Private = 2,
    }

    /// <summary>
    /// <c>MTLVertexStepFunction</c>, an <c>NSUInteger</c>. The three a buffer layout can take without
    /// tessellation.
    /// <para>
    /// <c>PerPatch</c> AND <c>PerPatchControlPoint</c> ARE ABSENT because they are tessellation-only and the seam
    /// has no tessellation at all. <see cref="Constant"/> IS here even though nothing selects it, because it is
    /// the value a step function holds when a stride is set and a step function is not, and a reader comparing
    /// against the Metal headers should not have to wonder what zero means.
    /// </para>
    /// </summary>
    internal enum MTLVertexStepFunction : ulong
    {
        /// <summary>Fetch the same element for every vertex and instance. Never selected here.</summary>
        Constant = 0,

        /// <summary>Advance per vertex, which is the seam's step rate of 0.</summary>
        PerVertex = 1,

        /// <summary>Advance per instance, which is the seam's step rate of 1 or more.</summary>
        PerInstance = 2,
    }

    /// <summary>
    /// <c>MTLCompareFunction</c>, an <c>NSUInteger</c>. The full set, and the map in <c>MetalFormats</c> is total
    /// over <see cref="GpuComparison"/>, so a complete table reads better than a subset a reader has to trust.
    /// </summary>
    internal enum MTLCompareFunction : ulong
    {
        /// <summary>Never passes.</summary>
        Never = 0,

        /// <summary>Passes if less.</summary>
        Less = 1,

        /// <summary>Passes if equal.</summary>
        Equal = 2,

        /// <summary>Passes if less or equal, which is the 3D model pass's depth test.</summary>
        LessEqual = 3,

        /// <summary>Passes if greater.</summary>
        Greater = 4,

        /// <summary>Passes if not equal.</summary>
        NotEqual = 5,

        /// <summary>Passes if greater or equal.</summary>
        GreaterEqual = 6,

        /// <summary>Always passes, which is what a depth-test-off pipeline declares.</summary>
        Always = 7,
    }

    /// <summary>
    /// <c>MTLBlendFactor</c>, an <c>NSUInteger</c>. The eleven <see cref="GpuBlendFactor"/> can express plus the
    /// two Metal names the seam spells differently, and the dual-source and saturated members are absent for
    /// <see cref="MTLVertexFormat"/>'s reason: the list is a statement about what this backend asks for.
    /// </summary>
    internal enum MTLBlendFactor : ulong
    {
        /// <summary>Zero.</summary>
        Zero = 0,

        /// <summary>One.</summary>
        One = 1,

        /// <summary>Source colour.</summary>
        SourceColor = 2,

        /// <summary>One minus source colour.</summary>
        OneMinusSourceColor = 3,

        /// <summary>Source alpha, which the alpha and additive presets both take.</summary>
        SourceAlpha = 4,

        /// <summary>One minus source alpha, which the alpha preset takes as its destination factor.</summary>
        OneMinusSourceAlpha = 5,

        /// <summary>Destination colour.</summary>
        DestinationColor = 6,

        /// <summary>One minus destination colour.</summary>
        OneMinusDestinationColor = 7,

        /// <summary>Destination alpha.</summary>
        DestinationAlpha = 8,

        /// <summary>One minus destination alpha.</summary>
        OneMinusDestinationAlpha = 9,

        /// <summary>The constant blend colour, which the seam calls <c>BlendFactor</c> and sets with
        /// <c>-setBlendColor:</c> at the encoder.</summary>
        BlendColor = 11,

        /// <summary>One minus the constant blend colour.</summary>
        OneMinusBlendColor = 12,
    }

    /// <summary><c>MTLBlendOperation</c>, an <c>NSUInteger</c>. The full set, and the seam can express all
    /// five.</summary>
    internal enum MTLBlendOperation : ulong
    {
        /// <summary>Source plus destination.</summary>
        Add = 0,

        /// <summary>Source minus destination.</summary>
        Subtract = 1,

        /// <summary>Destination minus source.</summary>
        ReverseSubtract = 2,

        /// <summary>Component-wise minimum.</summary>
        Min = 3,

        /// <summary>Component-wise maximum.</summary>
        Max = 4,
    }

    /// <summary>
    /// <c>MTLColorWriteMask</c>, an <c>NSUInteger</c> of flags, and note that RED IS THE HIGH BIT: Metal orders
    /// this mask alpha, blue, green, red from bit 0 upward, which is the reverse of the reading order the name
    /// suggests.
    /// <para>
    /// ONLY <see cref="All"/> IS EVER SELECTED. The GPU seam carries no colour write mask at all, and
    /// <c>Veldrid.MTL.MTLPipeline</c> reaches the same value through <c>ColorWriteMask.GetOrDefault()</c>, whose
    /// default is every channel. The named members are here so the constant reads as a mask rather than as a
    /// magic 15.
    /// </para>
    /// </summary>
    [Flags]
    internal enum MTLColorWriteMask : ulong
    {
        /// <summary>Write nothing. Never selected.</summary>
        None = 0,

        /// <summary>Alpha, bit 0.</summary>
        Alpha = 1 << 0,

        /// <summary>Blue, bit 1.</summary>
        Blue = 1 << 1,

        /// <summary>Green, bit 2.</summary>
        Green = 1 << 2,

        /// <summary>Red, bit 3.</summary>
        Red = 1 << 3,

        /// <summary>Every channel, which is what every pipeline this backend creates writes.</summary>
        All = Red | Green | Blue | Alpha,
    }

    /// <summary>
    /// <c>MTLCommandBufferStatus</c>. An <c>NSInteger</c>, which is 64 bits everywhere Metal ships, so the
    /// underlying type is <c>long</c> (C# does not allow <c>nint</c> as an enum base).
    /// <para>
    /// The incumbent read this in exactly ONE place, <c>WaitForIdleCore</c>, to decide whether waiting is worth
    /// it. Decision M-G4 reads it at every completion instead, because <see cref="Error"/> is the only place a
    /// Metal device loss is ever reported and this is the flag that says an error is there to read.
    /// </para>
    /// </summary>
    internal enum MTLCommandBufferStatus : long
    {
        /// <summary>Created and not yet enqueued.</summary>
        NotEnqueued = 0,

        /// <summary>Enqueued, so its place in the queue's execution order is fixed.</summary>
        Enqueued = 1,

        /// <summary>Committed and waiting on the scheduler.</summary>
        Committed = 2,

        /// <summary>Scheduled: its dependencies are met and the GPU has it.</summary>
        Scheduled = 3,

        /// <summary>Finished successfully. The only status that is not a reason to look at
        /// <see cref="MTLCommandBuffer.Error"/>.</summary>
        Completed = 4,

        /// <summary>Failed. <see cref="MTLCommandBuffer.Error"/> carries an <c>NSError</c> whose code is an
        /// <see cref="MTLCommandBufferError"/>.</summary>
        Error = 5,
    }

    /// <summary>
    /// <c>MTLCommandBufferError</c>, the code on an <c>NSError</c> in the <c>MTLCommandBufferErrorDomain</c>. An
    /// <c>NSInteger</c>, so <c>long</c> for the same reason as the status above.
    /// <para>
    /// Transcribed for the CODES THIS BACKEND REPORTS rather than exhaustively, and the point of naming them at
    /// all is that the latch's header field carries a stable token a capture can group on across sessions. An
    /// unlisted code still latches and still reports, as its number.
    /// </para>
    /// </summary>
    internal enum MTLCommandBufferError : long
    {
        /// <summary>No error. What a completed command buffer's nil <c>NSError</c> reads as.</summary>
        None = 0,

        /// <summary>An internal driver error.</summary>
        Internal = 1,

        /// <summary>The command buffer took too long and the system killed it. One of the two codes that names a
        /// hung GPU rather than a bad command.</summary>
        Timeout = 2,

        /// <summary>A page fault the GPU could not service.</summary>
        PageFault = 3,

        /// <summary>Access to the device was revoked, which is what a process loses when the system takes the GPU
        /// away from it.</summary>
        AccessRevoked = 4,

        /// <summary>The process is not permitted to run this work.</summary>
        NotPermitted = 7,

        /// <summary>Out of memory. Notable because it is the one common code that is about the WORKLOAD rather
        /// than about the device.</summary>
        OutOfMemory = 8,

        /// <summary>A resource referenced by the command buffer was invalid.</summary>
        InvalidResource = 9,

        /// <summary>A memoryless render target ran out of tile memory.</summary>
        Memoryless = 10,

        /// <summary>The device was physically removed. The eGPU case, and the clearest device loss Metal
        /// reports.</summary>
        DeviceRemoved = 11,

        /// <summary>A shader overflowed its stack.</summary>
        StackOverflow = 12,
    }
}
