using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// A RESOURCE A BIND CAN READ, WITH NOTHING UNDER IT. <see cref="IMetalBindable"/> is the whole surface the
    /// bind flush reaches (a handle and a ring), so a texture and a sampler in a device-free bind test are two
    /// numbers rather than <c>MTLTexture</c>s nobody can make on Linux.
    /// <para>
    /// BOTH VALUES ARE SETTABLE, because their whole job is to CHANGE on disposal: the real wrappers answer
    /// <see cref="IntPtr.Zero"/> and null once released, which is what a bind of a resource disposed since its
    /// set was created degrades to. Buffers in these tests come from <see cref="MetalRingHarness"/> instead, so
    /// the ring composition runs against a real <see cref="MetalUniformRing"/> rather than a stand-in.
    /// </para>
    /// </summary>
    internal sealed class FakeMetalBindable : IMetalBindable
    {
        internal FakeMetalBindable(int handle) => BindHandle = new IntPtr(handle);

        public IntPtr BindHandle { get; set; }

        public MetalUniformRing? BindRing { get; set; }
    }

    /// <summary>Supplies the bundled graphics program and resource sets for Metal bind tests.</summary>
    internal static class MetalBindProgram
    {
        static readonly Lazy<GpuShaderProgram> Bundled = new(() =>
            GpuShaderBundle.FromAssembly(typeof(MetalBindProgram).Assembly).Get("landing12Metal.bind"));

        /// <summary>
        /// THE BUFFER-OFFSET ALIGNMENT THE DEVICE-FREE BIND TESTS STAND A DEVICE UP WITH. On a real run this is
        /// <c>MetalDeviceFacts.BufferOffsetAlignment</c>, read off the <c>MTLDevice</c> at creation and refused
        /// unless M-M3's 256-byte ring stride is a multiple of it. 16 is what macOS actually reports through
        /// <c>minimumConstantBufferOffsetAlignment</c>, so a fixed 16 here is a realistic number rather than a
        /// permissive one, and it is deliberately NOT 256: a check against the stride would refuse offsets every
        /// shipped device accepts.
        /// </summary>
        internal const uint DeviceOffsetAlignment = 16;

        /// <summary>Set 0, binding 0: a uniform buffer BOTH stages read, and the one element declared
        /// dynamic.</summary>
        internal const int FrameBinding = 0;

        /// <summary>Set 0, binding 1: a uniform buffer only the fragment stage reads.</summary>
        internal const int MaterialBinding = 1;

        /// <summary>Set 0, binding 2: a texture only the fragment stage reads.</summary>
        internal const int TextureBinding = 2;

        /// <summary>Set 0, binding 3: a sampler only the fragment stage reads.</summary>
        internal const int SamplerBinding = 3;

        internal static GpuShaderProgram BundledProgram() => Bundled.Value;

        internal static MetalShaderIndexTable BundledTable() => MetalBundledProgram.Msl(BundledProgram()).Table;

        internal static MetalShaderIndexTable BufferTable(GpuResourceLayoutDescription[] layouts,
            params (int Set, int Binding, MetalShaderStage Stage, int Index)[] entries)
        {
            var table = new System.Collections.Generic.Dictionary<MetalIndexTableKey, MetalIndexTableEntry>();
            foreach (var (set, binding, stage, index) in entries)
                table.Add(new(set, binding, stage), new(MetalIndexSpace.Buffer, index));
            return new MetalShaderIndexTable(table, layouts);
        }

        /// <summary>
        /// A set matching that program's layout: two ring-backed buffers from <paramref name="harness"/> and a
        /// fabricated texture and sampler. Binding 0 applies the caller's per-draw offset, which is the one thing
        /// <c>GpuResourceLayoutElement.Dynamic</c> decides on this backend.
        /// </summary>
        /// <param name="harness">Where the two real rings come from.</param>
        /// <param name="frameBytes">The logical size of the dynamic uniform buffer. 64 rounds to a 256-byte
        /// segment stride, which leaves room for a caller offset and a window that does not fit it.</param>
        internal static MetalBoundSet Set(MetalRingHarness harness, uint frameBytes = 64)
        {
            MetalBuffer frame = harness.NewBuffer(frameBytes, KhaozEngine.Gpu.GpuBufferUsage.UniformBuffer);
            MetalBuffer material = harness.NewBuffer(32, KhaozEngine.Gpu.GpuBufferUsage.UniformBuffer);

            return Set(
                new MetalBoundResource(MetalIndexSpace.Buffer, frame, 0, frameBytes, AppliesCallerOffset: true),
                new MetalBoundResource(MetalIndexSpace.Buffer, material, 0, 32, AppliesCallerOffset: false),
                new MetalBoundResource(MetalIndexSpace.Texture, new FakeMetalBindable(0x7E11), 0, 0, false),
                new MetalBoundResource(MetalIndexSpace.Sampler, new FakeMetalBindable(0x5A11), 0, 0, false));
        }

        /// <summary>The same shape with the resources a caller chooses, so a test can hand in a disposed one or a
        /// second distinct set.</summary>
        internal static MetalBoundSet Set(params MetalBoundResource[] bindings)
        {
            bool dynamic = false;
            foreach (MetalBoundResource binding in bindings) dynamic |= binding.AppliesCallerOffset;

            return new MetalBoundSet(bindings, dynamic);
        }
    }

    /// <summary>
    /// A PROGRAM WHOSE VERTEX STAGE SAMPLES A TEXTURE, which is the shape that puts a texture and a sampler into
    /// the VERTEX argument tables. <see cref="MetalBindProgram"/>'s vertex function reads one buffer and nothing
    /// else, so <c>setVertexTextures:withRange:</c> and <c>setVertexSamplerStates:withRange:</c> had no fixture
    /// that could drive them: they were declared, called by the flush for any program that references them, and
    /// never once executed against a real encoder.
    ///
    /// <para><b>WHICH IS WHY THIS IS A SECOND PROGRAM RATHER THAN AN EDIT TO THE FIRST.</b> The partial-stage
    /// case (a stage with no entry for an element) is the thing 2.2b's rules are asserted against, and it needs a
    /// vertex function that reads LESS than the fragment one. Widening that fixture to sample would delete the
    /// case it exists for.</para>
    ///
    /// <para><b>IT IS THE SHAPE ROW 14's FIRST WATER DRAW HAS</b>, which is the measured worst full activation of
    /// the shipped catalog: the only program whose two stages between them read all three argument tables. The
    /// vertex stage samples with an explicit LOD because implicit derivatives exist in a fragment function
    /// alone.</para>
    /// </summary>
    internal static class MetalVertexSamplingProgram
    {
        /// <summary>Set 0, binding 0: a uniform buffer both stages read, declared dynamic.</summary>
        internal const int FrameBinding = 0;

        /// <summary>Set 0, binding 1: a uniform buffer only the fragment stage reads, so the partial-stage case
        /// survives here too.</summary>
        internal const int MaterialBinding = 1;

        /// <summary>Set 0, binding 2: a texture BOTH stages read.</summary>
        internal const int TextureBinding = 2;

        /// <summary>Set 0, binding 3: a sampler BOTH stages read.</summary>
        internal const int SamplerBinding = 3;

        internal static GpuShaderProgram BundledProgram()
            => GpuShaderBundle.FromAssembly(typeof(MetalVertexSamplingProgram).Assembly)
                .Get("landing12Metal.bind-vertex-sampling");
    }

    /// <summary>
    /// TWO SETS, THREE BUFFERS, BOTH STAGES READING ALL OF THEM, and a real index table again rather than a
    /// hand-built one. <see cref="MetalBindProgram"/> is the PARTIAL-STAGE fixture and deliberately has one set,
    /// which leaves two shapes it cannot produce.
    ///
    /// <para><b>A SECOND SLOT, so a flush can throw on slot 1 with slot 0's entries already staged.</b> That is
    /// the door the whole-flush refusal closes: entries staged before the throw are still in the batch when the
    /// next draw emits, and the next draw emits into whichever stage it reaches first.</para>
    ///
    /// <para><b>AND THREE BUFFERS IN ONE STAGE'S TABLE, so a nil can sit BETWEEN two live handles</b> in a run
    /// long enough for the middle to be a middle. A two-element run's nil is always at an end, where "the run
    /// does not split" and "the run stopped early" look identical.</para>
    /// </summary>
    internal static class MetalTwoSetProgram
    {
        /// <summary>Set 0, binding 0: a uniform buffer both stages read, declared dynamic.</summary>
        internal const int FrameBinding = 0;

        /// <summary>Set 0, binding 1: the buffer that sits in the MIDDLE of the buffer run.</summary>
        internal const int MaterialBinding = 1;

        /// <summary>Set 1, binding 0: the third buffer, on its own slot.</summary>
        internal const int ObjectBinding = 0;

        internal static MetalShaderIndexTable Table()
        {
            var program = GpuShaderBundle.FromAssembly(typeof(MetalTwoSetProgram).Assembly)
                .Get("landing12Metal.bind-two-sets");
            return MetalBundledProgram.Msl(program).Table;
        }
    }
}
