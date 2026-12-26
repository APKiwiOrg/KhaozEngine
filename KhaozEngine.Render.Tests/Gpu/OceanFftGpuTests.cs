using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using static KhaozEngine.Tests.Gpu.OceanReferenceMaps;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// On-device coverage of the FFT ocean producer: the two shared-memory compute kernels, the fused spectrum
    /// evolution and map assembly, and the foam accumulator.
    /// <para>
    /// The reference is a NAIVE direct 2D DFT of the same baked spectrum, not a second copy of the same butterfly.
    /// That distinction is the point: 15.2.0's <c>ComputeFftGpuTests</c> already proved a Stockham transform
    /// against a Stockham reference, and this program deliberately restructured the kernels (in-place
    /// decimation-in-time, four packed fields, everything either side fused in) - so what needs proving here is
    /// that the RESTRUCTURE still computes the transform, which a same-algorithm reference cannot tell you. At
    /// N = 32 the O(N^4) reference is about four million complex operations, which costs nothing and is beyond
    /// argument.
    /// </para>
    /// <para>
    /// Sizes stay small deliberately: these run on lavapipe and WARP as well as Metal.
    /// </para>
    /// </summary>
    public sealed class OceanFftGpuTests
    {
        const int N = 32;

        static WaterSeaState Sea() => new()
        {
            WindSpeed = 11f,
            WindDirectionDegrees = 30f,
            FetchKilometres = 120f,
            DepthMetres = 60f,
            DirectionalSpread = 0.75f,
            SwellAmount = 0.4f,
            SwellDirectionDegrees = 30f,
            Choppiness = 1.1f,
            SmallWaveCutoffMetres = 0.02f,
            Seed = 3,
            CascadeCount = 2,
            CascadeTileMetres = 250f,
            CascadeTileRatio = 4.2f,
            CascadeResolution = N,
            FoamGain = 1.6f,
            FoamJacobianBias = 0.55f,
            FoamDissipationPerSecond = 0.5f,
        };

        static WaterSettings Settings(WaterSeaState sea)
            => new() { WaveSource = WaterWaveSource.FftOcean, SeaState = sea };

        // ---- The transform itself --------------------------------------------------------------------------

        [GpuTheory]
        [InlineData(32)]
        [InlineData(64)]
        [InlineData(128)]
        [InlineData(256)]
        public void TheProducedMapsMatchADirectDftOfTheSameSpectrum(int resolution)
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            WaterSeaState sea = Sea();
            sea.CascadeResolution = resolution;
            // Sampling the larger grids bounds the direct DFT cost on software backends.
            int[] texels = resolution == N ? Enumerable.Range(0, N * N).ToArray() :
                [0, 1, resolution / 2 + 3, resolution + 19, 7 * resolution + 11,
                    resolution * resolution / 2 + resolution - 1, (resolution - 2) * resolution + 3,
                    resolution * resolution - 1];
            const float time = 4.25f;

            using var producer = new OceanFftProducer(dev);
            Assert.True(RunFrame(dev, producer, Settings(sea), time), "the producer refused to run on a compute device");
            Assert.Equal(1, producer.LastStallCount);

            for (int cascade = 0; cascade < sea.CascadeCount; cascade++)
            {
                AssertCascade(sea, cascade, time, texels, ReadLayer(dev, producer.Map, (uint)cascade),
                    ReadLayer(dev, producer.Map, (uint)(sea.CascadeCount + cascade)));
            }
        }

        [GpuTheory]
        [InlineData(32)]
        [InlineData(64)]
        [InlineData(128)]
        [InlineData(256)]
        public void ParsevalHoldsBetweenTheSpectrumAndTheHeightMap(int resolution)
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            WaterSeaState sea = Sea();
            sea.CascadeResolution = resolution;
            const float time = 1.75f;
            using var producer = new OceanFftProducer(dev);
            Assert.True(RunFrame(dev, producer, Settings(sea), time));

            for (int cascade = 0; cascade < sea.CascadeCount; cascade++)
            {
                // The unnormalized inverse transform's mean square equals the summed spectral energy.
                Vector2[] evolved = EvolvedSpectrum(sea, cascade, time);
                double spectral = 0;
                foreach (Vector2 v in evolved) spectral += (double)v.X * v.X + (double)v.Y * v.Y;

                float[] disp = ReadLayer(dev, producer.Map, (uint)cascade);
                double spatial = 0, mean = 0;
                for (int i = 0; i < resolution * resolution; i++) { float h = disp[i * 4 + 1]; spatial += (double)h * h; mean += h; }
                spatial /= resolution * resolution;
                mean /= resolution * resolution;

                Assert.True(spectral > 1e-9, $"cascade {cascade} carries no energy at all");
                Assert.True(Math.Abs(spatial - spectral) <= 0.06 * spectral,
                    $"cascade {cascade} Parseval mismatch: map mean square {spatial}, spectrum {spectral}");
                // A wave spectrum has no zero-frequency term, so the surface has to sit on the still-water plane.
                Assert.True(Math.Abs(mean) <= 0.02 * Math.Sqrt(spectral),
                    $"cascade {cascade} height map has a mean offset of {mean}");
            }
        }

        [GpuFact]
        public void TheSameSeedAndTimeProduceIdenticalMapsTwice()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            WaterSeaState sea = Sea();
            const float time = 3.5f;

            float[] first, second;
            using (var a = new OceanFftProducer(dev))
            {
                Assert.True(RunFrame(dev, a, Settings(sea), time));
                first = ReadLayer(dev, a.Map, 0);
            }
            using (var b = new OceanFftProducer(dev))
            {
                Assert.True(RunFrame(dev, b, Settings(Sea()), time));
                second = ReadLayer(dev, b.Map, 0);
            }

            // Bitwise, not within a tolerance: same seed, same time, same everything, so a difference is a real
            // dependence on something that should not be in the model (an uninitialized buffer, a stale frame).
            Assert.Equal(first, second);
        }

        [GpuFact]
        public void ADifferentSeedGivesADifferentSurfaceOfTheSameSize()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            const float time = 2f;
            using var a = new OceanFftProducer(dev);
            WaterSeaState seaA = Sea();
            Assert.True(RunFrame(dev, a, Settings(seaA), time));
            float[] first = ReadLayer(dev, a.Map, 0);
            double rmsA = RootMeanSquare(first, 1);

            WaterSeaState seaB = Sea();
            seaB.Seed = 99;
            using var b = new OceanFftProducer(dev);
            Assert.True(RunFrame(dev, b, Settings(seaB), time));
            float[] second = ReadLayer(dev, b.Map, 0);
            double rmsB = RootMeanSquare(second, 1);

            Assert.NotEqual(first, second);
            // Same sea state, different realization: the wave HEIGHT is a property of the spectrum, so the two
            // must agree on it even though no texel matches.
            Assert.True(Math.Abs(rmsA - rmsB) < 0.35 * Math.Max(rmsA, rmsB),
                $"two seeds of one sea state disagree on wave height: {rmsA} vs {rmsB}");
        }

        // ---- Foam ------------------------------------------------------------------------------------------

        [GpuFact]
        public void FoamStaysInRangeAccumulatesThenDissipates()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            // A young, steep, hard-blown sea on a small tile, so the peak wavelength lands well inside what a
            // 32-point grid can resolve and the surface actually folds. A default ocean sea state has its peak at
            // 100-plus metres, which a 32-point 250 metre tile barely samples: no fold, no foam, and a test that
            // would fail for the sea state rather than for the foam model.
            WaterSeaState sea = Sea();
            sea.WindSpeed = 20f;
            sea.FetchKilometres = 2f;
            sea.CascadeTileMetres = 60f;
            sea.CascadeCount = 1;
            sea.Choppiness = 2.5f;
            sea.FoamGain = 8f;
            sea.FoamJacobianBias = 0.9f;
            WaterSettings settings = Settings(sea);

            using var producer = new OceanFftProducer(dev);

            // Frame 1 has no delta, so foam starts at exactly zero: the accumulator is state, not a per-frame
            // function of the current fold, and this pins that it starts empty rather than at whatever the buffer
            // happened to contain.
            Assert.True(RunFrame(dev, producer, settings, 0f));
            float[] frame1 = ReadLayer(dev, producer.Map, 1);   // one cascade, so the derivative layer is 1
            AssertFoamInRange(frame1, out float initial);
            Assert.Equal(0f, initial);

            // Assert the PREMISE separately from the behaviour, so a future failure says which one broke.
            float minJacobian = float.MaxValue;
            for (int i = 0; i < N * N; i++) minJacobian = MathF.Min(minJacobian, frame1[i * 4 + 3]);
            Assert.True(minJacobian < sea.FoamJacobianBias,
                $"this sea never folds (min jacobian {minJacobian} >= bias {sea.FoamJacobianBias}), so the foam " +
                "model is not what is being tested here - retune the sea state, not the model");

            float t = 0f;
            for (int i = 0; i < 24; i++) { t += 1f / 60f; Assert.True(RunFrame(dev, producer, settings, t)); }
            AssertFoamInRange(ReadLayer(dev, producer.Map, 1), out float grown);
            Assert.True(grown > 0.02f, $"a folding sea produced no foam at all after 24 frames (peak {grown})");

            // Turn the injection off and let it run: what is left has to decay away, which is the half of the model
            // a per-frame foam function does not have.
            sea.FoamGain = 0f;
            for (int i = 0; i < 90; i++) { t += 1f / 60f; Assert.True(RunFrame(dev, producer, settings, t)); }
            AssertFoamInRange(ReadLayer(dev, producer.Map, 1), out float decayed);
            Assert.True(decayed < grown * 0.6f, $"foam did not dissipate: peak went {grown} -> {decayed}");
        }

        // ---- Reconfiguration -------------------------------------------------------------------------------

        /// <summary>
        /// Changing the cascade count or the resolution rebuilds every resource whose SHAPE depends on them - the
        /// buffers, the map array, and (because compute specialization constants are not exposed, #312, so the
        /// resolution is substituted into the source) both pipelines. It is the one path that disposes live GPU
        /// resources mid-session, so it is also the one that can leave a dangling binding or drop work on the
        /// floor. Ends back at the original shape to prove the rebuild is not one-way.
        /// </summary>
        [GpuFact]
        public void ChangingTheCascadeCountOrResolutionRebuildsAndKeepsProducing()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            using var producer = new OceanFftProducer(dev);
            float t = 0f;
            foreach ((int cascades, int resolution) in new[] { (2, N), (3, N), (3, 64), (1, 64), (2, N) })
            {
                WaterSeaState sea = Sea();
                sea.CascadeCount = cascades;
                sea.CascadeResolution = resolution;
                t += 1f / 60f;
                Assert.True(RunFrame(dev, producer, Settings(sea), t));
                Assert.Equal(cascades, producer.CascadeCount);
                Assert.Equal(resolution, producer.Resolution);

                // Read the coarsest cascade's height back rather than trusting the counters: a rebuild that left a
                // stale binding behind would still report the new shape while producing nothing.
                float[] disp = ReadLayer(dev, producer.Map, 0);
                Assert.True(RootMeanSquare(disp, 1) > 1e-4,
                    $"cascades={cascades} res={resolution}: the rebuilt producer wrote a flat height map");
            }
        }

        // ---- Capability gate -------------------------------------------------------------------------------

        [GpuFact]
        public void ProceduralModeProducesNoMapsAndCostsNoStall()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;

            using var producer = new OceanFftProducer(dev);
            var settings = new WaterSettings();   // Procedural is the default
            // No plane wants the ocean, which is what the renderer computes for a Procedural scene with no
            // per-plane override. The gate is the caller's demand now, not settings.WaveSource.
            producer.Prepare(settings, 1f, wantOcean: false);
            using IGpuCommandList cl = dev.Factory.CreateCommandList();
            cl.Begin();
            bool active = producer.Record(cl);
            cl.End();
            dev.Submit(cl);
            dev.WaitForIdle();

            Assert.False(active);
            Assert.False(producer.Active);
            Assert.Equal(0, producer.LastStallCount);
            // Still bindable: the water pipeline's resource layout is the same shape in both modes, so the
            // placeholders have to exist even on a device that never runs a dispatch.
            Assert.NotNull(producer.Map);
            Assert.NotNull(producer.Sampler);
        }

        // ---- Cost ------------------------------------------------------------------------------------------

        /// <summary>Priming drains once and inter-frame row reuse eliminates steady-state drains.</summary>
        [GpuFact]
        public void OnePrimingStallThenNoneAtEveryCascadeCountAndResolution()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            foreach ((int cascades, int resolution) in new[] { (1, 32), (2, 32), (3, 32), (3, 64) })
            {
                WaterSeaState sea = Sea();
                sea.CascadeCount = cascades;
                sea.CascadeResolution = resolution;
                WaterSettings settings = Settings(sea);

                using var producer = new OceanFftProducer(dev);
                const int frames = 8;
                for (int i = 0; i < frames; i++)
                {
                    Assert.True(RunFrame(dev, producer, settings, i / 60f));
                    // Frame 0 has no prior row output and produces its own, with the one drain that costs. Every
                    // frame after it consumes what the frame before wrote, so nothing waits mid-frame.
                    Assert.Equal(i == 0 ? 1 : 0, producer.LastStallCount);
                    if (i > 0) Assert.Equal(0d, producer.LastStallMs);
                }
                Assert.Equal(cascades, producer.CascadeCount);
                Assert.Equal(resolution, producer.Resolution);
            }
        }

        /// <summary>
        /// The ping-pong's fidelity claim, on the device rather than on the clock (<c>OceanFrameClockTests</c> owns
        /// the arithmetic): a producer run frame after frame lands on the SAME maps a producer run once at that
        /// frame's time does, because the row pass was dispatched one frame ahead in time. Bitwise, not within a
        /// tolerance - the compensation is either exactly one frame or it is a phase shift.
        /// <para>
        /// The frame step is 1/64 s rather than 1/60 so that <c>t + dt</c> is exactly <c>t</c> of the next frame in
        /// binary floating point. At 1/60 the extrapolation lands within half a float ULP of the next frame's time
        /// instead of on it, which is nothing anyone can see (five orders of magnitude under the half-float maps'
        /// own resolution) but is not a thing to assert bitwise.
        /// </para>
        /// </summary>
        [GpuTheory]
        [InlineData(32)]
        [InlineData(64)]
        [InlineData(128)]
        [InlineData(256)]
        public void RunningFrameAfterFrameProducesTheSameMapsAsASingleFrameAtThatTime(int resolution)
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice dev = gpu.GpuDevice;
            Assert.True(dev.Capabilities.SupportsCompute, $"{dev.Backend} reports no compute support");

            WaterSeaState sea = Sea();
            sea.CascadeResolution = resolution;
            // The foam accumulator is deliberate frame-crossing state (a 6 frame run has integrated it and a single
            // frame has not), so take it out of the comparison and leave the transform itself to answer.
            sea.FoamGain = 0f;
            WaterSettings settings = Settings(sea);
            const int frames = 6;
            const float step = 1f / 64f;

            using var streamed = new OceanFftProducer(dev);
            for (int i = 0; i < frames; i++) Assert.True(RunFrame(dev, streamed, settings, i * step));
            float[] streamedDisplacement = ReadLayer(dev, streamed.Map, 0);
            float[] streamedDerivatives = ReadLayer(dev, streamed.Map, (uint)sea.CascadeCount);

            using var single = new OceanFftProducer(dev);
            Assert.True(RunFrame(dev, single, settings, (frames - 1) * step));
            Assert.Equal(ReadLayer(dev, single.Map, 0), streamedDisplacement);
            Assert.Equal(ReadLayer(dev, single.Map, (uint)sea.CascadeCount), streamedDerivatives);
        }

        // ---- Motion direction (headless, CPU mirror only) --------------------------------------------------
        //
        // Closes the test gap that let #342 ship twice: nothing in this file (or anywhere else) checked which
        // WAY the surface travels, only that it matched a reference computed by the same buggy convention. These
        // two tests are deliberately headless [Theory]/[Fact] rather than [GpuFact] - the software CI legs are
        // already slow (#332), and the CPU mirror is already pinned bit-identical to the GPU kernel by
        // TheProducedMapsMatchADirectDftOfTheSameSpectrum above, so a GPU round trip would add cost without
        // adding coverage.

        /// <summary>
        /// The CPU-mirrored evolved spectrum reconstructs a height field that travels ALONG
        /// <see cref="WaterSeaState.WindDirectionDegrees"/>, not against it (KhaozEngine#342: the evolution's
        /// time sign was flipped, so the sea ran wind+180 from 16.3.0 until this fix, invisible until 16.5.0's
        /// onshore focus made heading position-dependent). Measures the field's bulk translation between two
        /// close times via global Lucas-Kanade optical flow (the standard PIV technique for recovering a single
        /// dominant motion vector from a noisy, multi-component field) and checks its heading against the wind,
        /// at two different wind angles so the check cannot pass by an accidental axis symmetry (a sign error on
        /// only one of kx/kz, say, would still fail one of the two).
        /// </summary>
        [Theory]
        [InlineData(40f)]
        [InlineData(197f)]
        public void FftHeightFieldTravelsAlongTheWindNotAgainstIt(float windDegrees)
        {
            WaterSeaState sea = Sea();
            sea.WindDirectionDegrees = windDegrees;
            sea.SwellDirectionDegrees = windDegrees;   // keep swell aligned: one clean dominant heading to measure
            sea.DirectionalSpread = 0.9f;              // narrow the lobe so the field has one heading, not a spread
            sea.SwellAmount = 0.5f;
            const int cascade = 0;
            const float t0 = 10f, dt = 0.35f;          // away from t=0 so sin/cos are both nonzero either side

            Reference r1 = ReferenceMaps(sea, cascade, t0);
            Reference r2 = ReferenceMaps(sea, cascade, t0 + dt);
            float tile = OceanSpectrum.TileMetres(cascade, sea.CascadeTileMetres, sea.CascadeTileRatio);
            float cellMetres = tile / N;

            (float dx, float dz) = OpticalFlowShift(r1.Height, r2.Height, N, cellMetres);
            float shift = MathF.Sqrt(dx * dx + dz * dz);
            Assert.True(shift > 0.5f,
                $"wind {windDegrees} deg: no coherent motion measured ({shift:F3} m over {dt}s) - " +
                "the test cannot judge a heading from this");

            float measuredDeg = MathF.Atan2(dz, dx) * (180f / MathF.PI);
            if (measuredDeg < 0f) measuredDeg += 360f;
            float diff = MathF.Abs(((measuredDeg - windDegrees + 540f) % 360f) - 180f);
            Assert.True(diff < 45f,
                $"wind {windDegrees} deg but the field's crests moved toward {measuredDeg:F1} deg " +
                $"(off by {diff:F1} deg, shift {shift:F3} m) - travelling against the wind is exactly #342");
        }

        /// <summary>
        /// Global Lucas-Kanade optical flow: the single (dx, dz) world-space displacement that best explains
        /// <c>h2(x) - h1(x) ~= -(dx, dz) . grad(h1(x))</c> across every texel of the (periodic) grid, via central
        /// differences. Robust to a multi-component field because it is a least-squares fit over every texel at
        /// once rather than a single-sample measurement - the dominant (most energetic, longest-wavelength)
        /// component naturally has the largest gradients and controls the fit. Returns a world-space
        /// displacement in metres, not a velocity: this test only reads its direction, never its magnitude.
        /// </summary>
        static (float, float) OpticalFlowShift(float[] h1, float[] h2, int n, float cellMetres)
        {
            double sxx = 0, sxz = 0, szz = 0, sxt = 0, szt = 0;
            for (int pz = 0; pz < n; pz++)
            {
                int zp = (pz + 1) % n, zm = (pz - 1 + n) % n;
                for (int px = 0; px < n; px++)
                {
                    int xp = (px + 1) % n, xm = (px - 1 + n) % n;
                    double hx = (h1[pz * n + xp] - h1[pz * n + xm]) / (2.0 * cellMetres);
                    double hz = (h1[zp * n + px] - h1[zm * n + px]) / (2.0 * cellMetres);
                    double ht = h2[pz * n + px] - h1[pz * n + px];
                    sxx += hx * hx; sxz += hx * hz; szz += hz * hz;
                    sxt += hx * ht; szt += hz * ht;
                }
            }
            // Solve [sxx sxz; sxz szz] . (dx, dz) = -[sxt, szt].
            double det = sxx * szz - sxz * sxz;
            if (Math.Abs(det) < 1e-12) return (0f, 0f);
            double dx = (-sxt * szz + szt * sxz) / det;
            double dz = (-szt * sxx + sxt * sxz) / det;
            return ((float)dx, (float)dz);
        }

        // ---- harness ---------------------------------------------------------------------------------------

        /// <summary>One producer frame in the two phases the water renderer drives it in: prepare (the bake, the
        /// clock and any priming submission) with no list open, then record the dispatches into the caller's list,
        /// which is submitted afterwards.</summary>
        static bool RunFrame(IGpuDevice dev, OceanFftProducer producer, WaterSettings settings, float time)
        {
            producer.Prepare(settings, time, wantOcean: true);
            using IGpuCommandList cl = dev.Factory.CreateCommandList();
            cl.Begin();
            bool active = producer.Record(cl);
            cl.End();
            dev.Submit(cl);
            dev.WaitForIdle();
            return active;
        }

        static double RootMeanSquare(float[] rgba, int channel)
        {
            double sum = 0;
            int count = rgba.Length / 4;
            for (int i = 0; i < count; i++) { double v = rgba[i * 4 + channel]; sum += v * v; }
            return Math.Sqrt(sum / count);
        }

        static void AssertFoamInRange(float[] deriv, out float peak)
        {
            peak = 0f;
            for (int i = 0; i < deriv.Length / 4; i++)
            {
                float foam = deriv[i * 4 + 2];
                Assert.InRange(foam, 0f, 1f);
                peak = MathF.Max(peak, foam);
            }
        }
    }
}
