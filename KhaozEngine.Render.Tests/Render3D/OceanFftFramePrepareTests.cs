using System;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>
    /// The FFT ocean's two-phase frame (#423), checked headless on
    /// <see cref="OpenListTrackingGpuDevice"/> - no GPU, so it runs under a plain <c>dotnet test</c>.
    /// <para>
    /// The bug this locks out was not a wrong picture, it was a wrong ORDER: the priming pass opened, submitted
    /// and drained a command list of its own while the scene's frame list was still recording. On Direct3D11 in
    /// immediate-context mode a command list is the device's immediate context and opening one resets it, so the
    /// frame's bindings went away underneath it and the device faulted several draws later. Nothing about that is
    /// visible in an image, and it reproduces on a backend the dev machine does not have, so the invariant is
    /// asserted directly instead: while one list is recording, nobody opens another. The same shape guards the
    /// seven latent sites in
    /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/424">#424</see>.
    /// </para>
    /// </summary>
    public sealed class OceanFftFramePrepareTests
    {
        const float Dt = 1f / 60f;
        static readonly string[] Passes = ["ocean.column", "ocean.row"];
        static readonly int[] BundledResolutions = [32, 64, 128, 256];

        public static TheoryData<string, int> Variants
        {
            get
            {
                var cases = new TheoryData<string, int>();
                foreach (string id in Passes)
                for (int resolution = OceanSpectrum.MinResolution; resolution <= OceanSpectrum.MaxResolution; resolution *= 2)
                    cases.Add(id, resolution);
                return cases;
            }
        }

        [Theory, MemberData(nameof(Variants))]
        public void Every_ocean_variant_matches_its_producers_layout_and_workgroup(string id, int resolution)
        {
            using var device = new OpenListTrackingGpuDevice { ObserveComputePipelines = true };
            using var producer = new OceanFftProducer(device);
            var settings = OceanSettings();
            settings.SeaState.CascadeResolution = resolution;
            producer.Prepare(settings, 0f, wantOcean: true);

            var observed = device.ComputePipelines.ToDictionary(p => p.Program.Id, StringComparer.Ordinal);
            Assert.Equal(Passes, observed.Keys.Order(StringComparer.Ordinal));

            GpuShaderBinding[] bindings = id == "ocean.row"
            ?
            [
                new("Params", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                new("H0Buf", 0, 1, GpuResourceKind.StructuredBufferReadWrite, 1, 0),
                new("WorkBuf", 0, 2, GpuResourceKind.StructuredBufferReadWrite, 2, 1),
            ]
            :
            [
                new("Params", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                new("WorkBuf", 0, 1, GpuResourceKind.StructuredBufferReadWrite, 1, 0),
                new("FoamBuf", 0, 2, GpuResourceKind.StructuredBufferReadWrite, 2, 1),
                new("OceanMap", 0, 3, GpuResourceKind.TextureReadWrite, 0, 2),
            ];

            var pipeline = observed[id];
            Assert.Equal(("n" + resolution, "computeMain"), (pipeline.Program.Variant, pipeline.Program.Compute.EntryPoint));
            Assert.Equal(bindings, pipeline.Program.Bindings);
            Assert.Equal(bindings.Select(binding => new GpuResourceLayoutElement(
                binding.Name, binding.Kind, GpuShaderStages.Compute)), Assert.Single(pipeline.Layouts).Elements);
            Assert.Equal(((uint)resolution / 2, 1u, 1u), pipeline.GroupSize);
            AssertEmittedSlots(pipeline.Program.Compute, bindings);
        }

        static void AssertEmittedSlots(GpuShaderStageCode code, GpuShaderBinding[] bindings)
        {
            Assert.Equal(bindings.Length, Regex.Matches(code.Msl, @"\[\[\s*(?:buffer|texture|sampler)\(\d+\)\s*\]\]").Count);
            Assert.Equal(bindings.Length, Regex.Matches(code.Hlsl, @"\bregister\s*\(").Count);
            foreach (var binding in bindings)
            {
                string name = @"\b" + Regex.Escape(binding.Name) + @"(?:_\d+)?\s*";
                string space = binding.Kind == GpuResourceKind.TextureReadWrite ? "texture" : "buffer";
                string register = binding.Kind == GpuResourceKind.UniformBuffer ? "b" : "u";
                Assert.Matches(name + $@"\[\[\s*{space}\({binding.MetalIndex}\)\s*\]\]", code.Msl);
                Assert.Matches(name + $@":\s*register\({register}{binding.HlslRegister}\)", code.Hlsl);
            }
        }

        [Fact]
        public void The_shipped_compute_bundles_contain_exactly_the_ocean_and_coverage_kernels()
        {
            var ocean = from id in Passes
                        from resolution in BundledResolutions
                        select $"KhaozEngine.Render3D:{id}:n{resolution}";
            var coverage = CoverageCarryKernelTests.ProgramIds.Select(id => $"KhaozEngine.Render3D:{id}:");
            var expected = ocean.Concat(coverage);
            var discovered = ShippedShaderBundles.ComputeEntries()
                .Select(entry => $"{entry.Assembly}:{entry.Program.Id}:{entry.Program.Variant}");
            Assert.Equal(expected.Order(StringComparer.Ordinal), discovered.Order(StringComparer.Ordinal));

            var renderBundle = GpuShaderBundle.FromAssembly(typeof(OceanFftProducer).Assembly);
            Assert.DoesNotContain(renderBundle.Programs, program => program.Id.StartsWith("ocean.", StringComparison.Ordinal));
        }

        static WaterSettings OceanSettings()
        {
            var settings = new WaterSettings { WaveSource = WaterWaveSource.FftOcean };
            // The smallest sea the producer will build: this test is about frame structure, not about the surface,
            // and the CPU spectrum bake is the only slow part of it.
            settings.SeaState.CascadeCount = 1;
            settings.SeaState.CascadeResolution = 32;
            return settings;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Column_refusal_preserves_the_current_resources_and_allows_retry(bool replacing)
        {
            using var device = new OpenListTrackingGpuDevice();
            bool refuse = false;
            using var decorator = new ShaderOverrideGpuDevice(device, source => source, computeRefusal: program =>
                refuse && program.Id == "ocean.column"
                    ? new GpuCompiledShaderUnsupportedException(GpuCompiledShaderRefusal.CompiledProgramsUnavailable,
                        program.Id, program.Variant, typeof(ShaderOverrideGpuDevice))
                    : null);
            using var producer = new OceanFftProducer(decorator);
            using var frameList = device.Factory.CreateCommandList();
            var settings = OceanSettings();
            if (replacing)
                Frame(device, producer, settings, 0f, frameList);
            else
                producer.Prepare(settings, 0f, wantOcean: false);
            var originalMap = producer.Map;
            var originalResources = LiveResources(device);
            settings.SeaState.CascadeResolution = 64;

            refuse = true;
            var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(
                () => producer.Prepare(settings, Dt, wantOcean: true));
            Assert.Equal((GpuCompiledShaderRefusal.CompiledProgramsUnavailable, "ocean.column", "n64", typeof(ShaderOverrideGpuDevice)),
                (refusal.Reason, refusal.ProgramId, refusal.Variant, refusal.FactoryType));
            Assert.Same(originalMap, producer.Map);
            Assert.Equal(originalResources, LiveResources(device));

            refuse = false;
            Frame(device, producer, settings, Dt, frameList);
            Assert.Equal(64, producer.Resolution);
            Assert.NotSame(originalMap, producer.Map);
            producer.Dispose();
            Assert.Empty(LiveResources(device));
        }

        [Fact]
        public void A_native_column_refusal_during_prepare_keeps_the_previous_bake()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using var frameList = device.Factory.CreateCommandList();
            var settings = OceanSettings();
            Frame(device, producer, settings, 0f, frameList);
            var originalMap = producer.Map;
            var originalResources = LiveResources(device);
            settings.SeaState.CascadeResolution = 64;
            var expected = new NotSupportedException("planned native compute refusal");
            device.NativeComputeRefusal = program => program.Id == "ocean.column" && program.Variant == "n64"
                ? expected
                : null;

            var refusal = Assert.Throws<NotSupportedException>(() => producer.Prepare(settings, Dt, wantOcean: true));

            Assert.Same(expected, refusal);
            var column = Assert.Single(device.ComputeShaders, shader => shader.Program is { Id: "ocean.column", Variant: "n64" });
            Assert.True(column.CompilationReady);
            Assert.False(column.DeviceReady);
            Assert.Same(originalMap, producer.Map);
            Assert.Equal(originalResources, LiveResources(device));

            device.NativeComputeRefusal = null;
            producer.Prepare(settings, Dt, wantOcean: true);
            Assert.Equal(64, producer.Resolution);
            Assert.NotSame(originalMap, producer.Map);
            var replacement = device.ComputeShaders.Where(shader => !shader.Disposed).ToArray();
            Assert.Equal(Passes, replacement.Select(shader => shader.Program!.Id).Order(StringComparer.Ordinal));
            Assert.All(replacement, shader => Assert.True(shader.DeviceReady));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_failure_while_allocating_or_priming_discards_only_the_replacement(bool duringPrime)
        {
            using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
            using var producer = new OceanFftProducer(device);
            using var frameList = device.Factory.CreateCommandList();
            var settings = OceanSettings();
            Frame(device, producer, settings, 0f, frameList);
            var originalMap = producer.Map;
            var originalResources = LiveResources(device);

            settings.SeaState.CascadeResolution = 64;
            var failure = new InvalidOperationException("planned replacement failure");
            if (duringPrime)
                device.BeforeBegin = () => throw failure;
            else
                device.Resources.ResourceSetCreationFailure = _ =>
                {
                    Assert.Contains(device.PendingTextureSetup, texture => texture.Width == 64 && !texture.Disposed);
                    return failure;
                };
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => producer.Prepare(settings, Dt, wantOcean: true)));

            Assert.Same(originalMap, producer.Map);
            Assert.Equal(originalResources, LiveResources(device));
            Assert.Empty(device.PendingTextureSetup);
            Assert.False(device.SetupReferencedDisposedTexture);
            device.BeforeBegin = null;
            device.Resources.ResourceSetCreationFailure = null;
            Frame(device, producer, settings, Dt, frameList);
            Assert.Equal(64, producer.Resolution);
            producer.Dispose();
            Assert.Empty(LiveResources(device));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RebakePreservesTheOriginalRefusalWhenCleanupFails(bool failDrain)
        {
            using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
            using var producer = new OceanFftProducer(device);
            using var frameList = device.Factory.CreateCommandList();
            var settings = OceanSettings();
            Frame(device, producer, settings, 0f, frameList);
            var originalMap = producer.Map;
            settings.SeaState.CascadeResolution = 64;
            var setupFailure = new InvalidOperationException();
            var cleanupFailure = new InvalidOperationException();
            FakeTexture[] rejectedTextures = [];
            FakeBuffer? foam = null;
            device.Resources.ResourceSetCreationFailure = description =>
            {
                if (description.Resources is not [_, _, FakeBuffer candidate, IGpuTexture { Width: 64 }])
                    return null;
                rejectedTextures = device.PendingTextureSetup.ToArray();
                foam = candidate;
                if (!failDrain) candidate.OnDispose = () => throw cleanupFailure;
                return setupFailure;
            };
            if (failDrain) device.BeforeWaitForIdle = () => throw cleanupFailure;
            Exception failure;
            try
            {
                failure = Assert.Throws<InvalidOperationException>(() => producer.Prepare(settings, Dt, wantOcean: true));
            }
            finally
            {
                device.BeforeWaitForIdle = null;
                if (foam is not null) foam.OnDispose = null;
            }

            Assert.Same(setupFailure, failure);
            Assert.Same(originalMap, producer.Map);
            Assert.NotEmpty(rejectedTextures);
            Assert.All(rejectedTextures, texture => Assert.Equal(!failDrain, texture.Disposed));
            Assert.False(Assert.IsType<FakeBuffer>(foam).Disposed);

            device.Resources.ResourceSetCreationFailure = null;
            Frame(device, producer, settings, Dt, frameList);
            Assert.Equal(64, producer.Resolution);
            Assert.All(rejectedTextures, texture => Assert.True(texture.Disposed));
            Assert.True(Assert.IsType<FakeBuffer>(foam).Disposed);
            Assert.False(device.SetupReferencedDisposedTexture);
        }

        [Fact]
        public void RendererDisposalKeepsTheLiveAndRejectedOceanTexturesUntilSetupDrains()
        {
            using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
            using var retired = GpuRetireQueue.CreateFrameCounted(device, 3);
            using var water = new WaterRenderer(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), retired);
            var settings = OceanSettings();
            WaterPlane[] planes = [new(0, 0, 0, 5)];
            water.PrepareFrame(new FramePrepare(settings, planes, 0));
            var liveProgram = Assert.Single(device.Resources.ShaderSets, shaders => shaders.Program?.Id == "water.surface");
            var liveMap = Assert.Single(device.Resources.Textures, texture => texture.Usage.HasFlag(GpuTextureUsage.Storage));

            settings.SeaState.CascadeResolution = 64;
            var setupFailure = new InvalidOperationException();
            var rebakeDrainFailure = new InvalidOperationException();
            var disposeDrainFailure = new InvalidOperationException();
            device.Resources.ResourceSetCreationFailure = description =>
                description.Resources is [_, _, _, IGpuTexture { Width: 64 }] ? setupFailure : null;
            device.BeforeWaitForIdle = () => throw rebakeDrainFailure;
            FakeTexture[] rejected;
            try
            {
                Assert.Same(setupFailure, Assert.Throws<InvalidOperationException>(() =>
                    water.PrepareFrame(new FramePrepare(settings, planes, Dt))));
                rejected = device.PendingTextureSetup.ToArray();
                Assert.NotEmpty(rejected);
                Assert.All(rejected, texture => Assert.False(texture.Disposed));

                device.BeforeWaitForIdle = () => throw disposeDrainFailure;
                Assert.Same(disposeDrainFailure, Assert.Throws<InvalidOperationException>(water.Dispose));
            }
            finally { device.BeforeWaitForIdle = null; }

            Assert.All(rejected, texture => Assert.False(texture.Disposed));
            Assert.False(liveMap.Disposed);
            Assert.True(liveProgram.Disposed);
            water.Dispose();
            Assert.Empty(device.PendingTextureSetup);
            Assert.True(liveMap.Disposed);
            Assert.All(rejected, texture => Assert.True(texture.Disposed));
            Assert.False(device.SetupReferencedDisposedTexture);
        }

        [Fact]
        public void SceneDisposalReleasesWaterWithTheCompletedSceneDrain()
        {
            using var device = new OpenListTrackingGpuDevice { TrackTextureSetup = true };
            using var scene = new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm));
            scene.Post.Bloom.Enabled = false;
            scene.Post.Water.WaveSource = WaterWaveSource.FftOcean;
            scene.Post.Water.SeaState.CascadeResolution = 32;
            scene.Post.Water.SeaState.CascadeCount = 1;
            scene.Post.Water.Bathymetry = new WaterBathymetry(8, 0, 0, 10);
            scene.Begin();
            scene.DrawWater(new WaterPlane(1, 0, 1, .25f));
            int width = scene.Post.RenderWidth, height = scene.Post.RenderHeight;
            scene.PrepareFrame(width, height);
            using var commands = new RecordingGpuCommandList(new NullGpuCommandList());
            using var target = device.Factory.CreateFramebuffer(null, scene.ResolvedDepthTarget);
            scene.RenderInternal(commands, width, height, target);

            var oceanMap = Assert.Single(device.Resources.Textures, texture => texture.Usage.HasFlag(GpuTextureUsage.Storage));
            var bathymetry = Assert.Single(device.Resources.Textures, texture => texture.Width == 8
                && texture.Height == 8 && texture.Format == GpuPixelFormat.R16G16B16A16Float);
            var waterDraw = Assert.Single(commands.IndexedDraws,
                draw => draw.Pipeline is FakePipeline { Request.ProgramId: "water.surface" });
            var vertices = Assert.IsType<FakeBuffer>(waterDraw.VertexBuffer);
            var indices = Assert.IsType<FakeBuffer>(waterDraw.IndexBuffer);
            var drainRefusal = new InvalidOperationException();
            device.BeforeWaitForIdle = () =>
            {
                if (scene.DisposalSafeForDependants && !oceanMap.Disposed) throw drainRefusal;
            };
            Exception? failure;
            try { failure = Record.Exception(scene.Dispose); }
            finally { device.BeforeWaitForIdle = null; }

            Assert.True(oceanMap.Disposed);
            Assert.True(bathymetry.Disposed);
            Assert.True(vertices.Disposed);
            Assert.True(indices.Disposed);
            Assert.Null(failure);
            Assert.False(device.SetupReferencedDisposedTexture);
        }

        static IDisposable[] LiveResources(OpenListTrackingGpuDevice device) =>
        [
            .. device.Resources.Buffers.Where(b => !b.Disposed),
            .. device.Resources.Textures.Where(t => !t.Disposed),
            .. device.Resources.ResourceSets.Where(s => !s.Disposed),
            .. device.ComputeShaders.Where(s => !s.Disposed),
        ];

        // One frame the way the water renderer drives it: prepare with nothing open, then record into the frame's
        // list, which is already recording (that is the whole point - Record must be safe there).
        static void Frame(OpenListTrackingGpuDevice device, OceanFftProducer producer, WaterSettings settings,
            float time, IGpuCommandList frameList)
        {
            producer.Prepare(settings, time, wantOcean: true);
            frameList.Begin();
            Assert.True(producer.Record(frameList));
            frameList.End();
            device.Submit(frameList);
        }

        // The harness first. Every assertion below is "the peak never reached 2", which a tracker that counted
        // nothing would also satisfy, so prove it counts: this is the shape the ocean prime had before #423, and
        // the tracker must see it.
        [Fact]
        public void The_tracker_sees_a_nested_begin_when_there_is_one()
        {
            using var device = new OpenListTrackingGpuDevice();
            using IGpuCommandList outer = device.Factory.CreateCommandList();
            using IGpuCommandList inner = device.Factory.CreateCommandList();

            outer.Begin();
            inner.Begin();      // what PrimeRowPass used to do from inside the water pass
            inner.End();
            outer.End();

            Assert.Equal(2, device.PeakOpenLists);
            Assert.Equal(0, device.OpenLists);
        }

        [Fact]
        public void No_second_command_list_is_opened_while_the_frame_list_is_recording()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();
            WaterSettings settings = OceanSettings();

            float time = 0f;
            for (int i = 0; i < 4; i++, time += Dt) Frame(device, producer, settings, time, frameList);

            // A re-bake and a wave-clock jump are the other two triggers, and each primes on the frame it lands on.
            settings.SeaState.WindSpeed += 3f;
            Frame(device, producer, settings, time += Dt, frameList);
            Frame(device, producer, settings, time + 5f, frameList);

            Assert.Equal(0, device.OpenLists);
            Assert.Equal(1, device.PeakOpenLists);
        }

        [Fact]
        public void Every_prime_opens_its_list_before_the_frame_records_anything()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();
            WaterSettings settings = OceanSettings();

            int beforePrepare = device.Begins;
            producer.Prepare(settings, 0f, wantOcean: true);
            int afterPrepare = device.Begins;

            frameList.Begin();
            producer.Record(frameList);
            frameList.End();

            // The prime's list opened during Prepare, and Record opened nothing at all beyond the frame's own list.
            Assert.Equal(1, afterPrepare - beforePrepare);
            Assert.Equal(1, producer.LastStallCount);
            Assert.Equal(afterPrepare + 1, device.Begins);   // + the frame list itself
        }

        [Fact]
        public void The_prime_runs_once_per_trigger_and_not_on_a_steady_frame()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();
            WaterSettings settings = OceanSettings();

            float time = 0f;
            Frame(device, producer, settings, time, frameList);
            Assert.Equal(1, producer.LastStallCount);      // first ocean frame: no pending rows to consume

            for (int i = 0; i < 3; i++)
            {
                Frame(device, producer, settings, time += Dt, frameList);
                Assert.Equal(0, producer.LastStallCount);  // steady state: the ping-pong carries the rows
            }

            settings.SeaState.WindSpeed += 3f;             // re-bake: the pending rows came from the old spectrum
            Frame(device, producer, settings, time += Dt, frameList);
            Assert.Equal(1, producer.LastStallCount);

            Frame(device, producer, settings, time += Dt, frameList);
            Assert.Equal(0, producer.LastStallCount);

            // A gap wider than the frame-delta clamp is a discontinuity, not a frame, so the rows are stale.
            Frame(device, producer, settings, time + 5f, frameList);
            Assert.Equal(1, producer.LastStallCount);
        }

        // The atomicity gap between the two phases: Advance decides AND publishes "rows exist" in one step, but the
        // row dispatch lives in Record. A frame prepared and then never recorded (a host that bailed between the
        // phases, a dropped frame) would otherwise leave the clock believing in rows nothing produced, and the next
        // frame would consume the frame-before-last's rows silently, with no drain to notice it.
        [Fact]
        public void A_prepared_frame_that_never_recorded_re_primes_instead_of_consuming_rows_nobody_produced()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();
            WaterSettings settings = OceanSettings();

            float time = 0f;
            Frame(device, producer, settings, time, frameList);          // primes, records, rows are real
            Assert.Equal(1, producer.LastStallCount);

            producer.Prepare(settings, time += Dt, wantOcean: true);     // planned, and then the frame is dropped
            Assert.Equal(0, producer.LastStallCount);

            Frame(device, producer, settings, time += Dt, frameList);
            Assert.Equal(1, producer.LastStallCount);                    // re-primed rather than trusting the drop

            Frame(device, producer, settings, time + Dt, frameList);
            Assert.Equal(0, producer.LastStallCount);                    // and the steady state resumes
        }

        [Fact]
        public void Record_refuses_a_frame_that_was_never_prepared()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();

            frameList.Begin();
            Assert.Throws<InvalidOperationException>(() => producer.Record(frameList));
            frameList.End();

            // Refusing rather than preparing itself here, which would be the nested Begin this split exists to
            // remove.
            Assert.Equal(1, device.PeakOpenLists);
        }

        [Fact]
        public void A_frame_no_plane_wants_the_ocean_for_records_nothing_and_costs_no_list()
        {
            using var device = new OpenListTrackingGpuDevice();
            using var producer = new OceanFftProducer(device);
            using IGpuCommandList frameList = device.Factory.CreateCommandList();

            producer.Prepare(OceanSettings(), 0f, wantOcean: false);
            int begins = device.Begins;

            frameList.Begin();
            Assert.False(producer.Record(frameList));
            frameList.End();

            Assert.False(producer.Active);
            Assert.Equal(0, producer.LastStallCount);
            Assert.Equal(begins + 1, device.Begins);        // the frame's own list, nothing else
        }
    }
}
