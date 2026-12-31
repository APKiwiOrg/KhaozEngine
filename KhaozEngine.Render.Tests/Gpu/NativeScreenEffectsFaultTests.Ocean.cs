using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    /// <summary>A sea of the given shape, or a procedural one without any points.</summary>
    readonly record struct Swell(int Points, int Cascades = 2, int Seed = 3);

    [NativeRendererFaultTheory]
    [InlineData(false, DelayImageFailure, 2)]
    [InlineData(false, DelayBufferFailure, 3)]
    [InlineData(false, DelayDescriptorFailure, 4)]
    [InlineData(false, DelayPipelineFailure, 2)]
    [InlineData(true, DelayImageFailure, 2)]
    [InlineData(true, DelayBufferFailure, 3)]
    [InlineData(true, DelayDescriptorFailure, 4)]
    [InlineData(true, DelayPipelineFailure, 2)]
    public void ARefusedOceanShapeKeepsTheRecordedSeaAndTheRetryMatchesManaged(bool later, byte fault, int creations)
    {
        Swell first = new(later ? 64 : 0), next = new(128, 3);
        var managed = Evolve(RendererKind.Managed, refused: 0);
        var expected = Evolve(RendererKind.Native, refused: 0);
        Assert.True(PairedPixelComparison.Compare(0, 0, managed.Before, expected.Before, 48, 48).Passed);
        Assert.True(PairedPixelComparison.Compare(0, 0, managed.After, expected.After, 48, 48).Passed);
        Assert.NotEqual(expected.Before, expected.After);
        for (int i = 1; i <= creations; i++)
        {
            var retried = Evolve(RendererKind.Native, i);
            Assert.Equal(expected.Before, retried.Before);
            Assert.Equal(expected.After, retried.After);
            Assert.Equal(expected.Live, retried.Live);
        }

        (byte[] Before, byte[] After, (Rig.LiveObjects, uint) Live) Evolve(RendererKind renderer, int refused)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            var draw = Seas(scene);
            for (int step = 0; step < 3; step++) rig.Record(_ => draw(first, step));
            var before = rig.Pixels();
            if (refused != 0)
            {
                byte[] sea = OceanState(scene);
                scene.Begin();
                draw(next, 3);
                Assert.False(rig.TryRecordView(fault, refused));
                Assert.Equal(sea, OceanState(scene));
                // The wave time of the last frame again, so nothing moves.
                rig.Record(_ => draw(first, 2));
                Assert.Equal(before, rig.Pixels());
                Assert.Equal(sea, OceanState(scene));
            }
            scene.Begin();
            draw(next, 3);
            scene.PrepareFrame(48, 48);
            int made = rig.Created(fault, () => rig.RecordView());
            if (renderer == RendererKind.Native && refused == 0) Assert.Equal(creations, made);
            for (int step = 4; step < 8; step++)
            {
                rig.Record(_ => draw(next, step));
                rig.Live();
            }
            var after = rig.Pixels();
            var live = (rig.Live(), rig.LiveBuffers());
            rig.Close();
            return (before, after, live);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void ARefusedSpectrumKeepsTheRecordedSeaAndAReplacedOneOutlivesItsFrames(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        rig.ResetsUploadPool = true;
        var scene = rig.Scene;
        var draw = Seas(scene);
        // Larger than the small upload blocks free here, so each upload creates one beside the spectrum.
        Swell recorded = new(128, 3), next = recorded with { Seed = 4 };
        const int Buffers = 2;
        for (int step = 0; step < 3; step++) rig.Record(_ => draw(recorded, step));
        Settle(recorded);
        var pixels = rig.Pixels();
        byte[] sea = OceanState(scene);
        uint buffers = rig.LiveBuffers();
        for (int creation = 1; creation <= Buffers; creation++)
        {
            scene.Begin();
            draw(next, 3);
            rig.ResetUploadBlocks();
            for (int i = 0; i < creation; i++) rig.Control(DelayBufferFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure,
                Assert.Throws<NativeRendererException>(() => scene.PrepareFrame(extent, extent)).Reason);
            Assert.Equal(default, rig.Created(() => rig.Record(_ => draw(recorded, 2))));
            Assert.Equal(pixels, rig.Pixels());
            Assert.Equal(sea, OceanState(scene));
            Settle(recorded);
            Assert.Equal(buffers, rig.LiveBuffers());
        }

        Assert.Equal(Buffers, rig.Created(DelayBufferFailure, () => rig.Record(_ => draw(next, 3))));
        Assert.True(rig.LiveBuffers() > buffers);
        Assert.NotEqual(pixels, rig.Pixels());
        Settle(next);
        Assert.Equal(buffers, rig.LiveBuffers());
        rig.Close();

        void Settle(Swell swell)
        {
            for (int i = 0; i < 4; i++)
            {
                rig.Record(_ => draw(swell, swell == next ? 3 : 2));
                rig.Live();
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecordRefusedAfterTheKernelsCostsTheFoamOneStepOnlyWhenItIsSubmitted(bool submitted)
    {
        const int Extent = 48;
        Swell swell = new(64);
        var (expected, expectedFoam) = Evolve(refuse: false);
        var (maps, foam) = Evolve(refuse: true);
        if (!submitted)
        {
            Assert.Equal(expected, maps);
            Assert.Equal(expectedFoam, foam);
            return;
        }
        // The lanes of a texel hold the foam and what makes it. The levels below the first average them.
        int texels = foam.Length, moved = 0;
        for (int layer = 0; layer < 2 * swell.Cascades; layer++)
        {
            int start = layer * (maps.Length / (2 * swell.Cascades));
            for (int i = 0; i < swell.Points * swell.Points; i++)
            {
                ReadOnlySpan<float> texel = maps.AsSpan(start + i * 4, 4), control = expected.AsSpan(start + i * 4, 4);
                Assert.Equal((control[0], control[1], control[3]), (texel[0], texel[1], texel[3]));
                if (layer < swell.Cascades)
                {
                    Assert.Equal(control[2], texel[2]);
                    continue;
                }
                int at = (layer - swell.Cascades) * swell.Points * swell.Points + i;
                float again = Math.Clamp(expectedFoam[at] * MathF.Exp(-FoamDecay * OceanStep)
                    + MathF.Max(0f, FoamBias - control[3]) * FoamGain * OceanStep, 0f, 1f);
                Assert.InRange(foam[at] - again, -1e-3f, 1e-3f);
                if (foam[at] != expectedFoam[at]) moved++;
            }
        }
        Assert.InRange(moved, texels / 10, texels);

        (float[] Maps, float[] Foam) Evolve(bool refuse)
        {
            using var gpu = NativeRendererParityTests.OpenCandidate();
            using var other = NativeRendererParityTests.OpenCandidate();
            using var foreignTexture = other.GpuDevice.Factory.CreateTexture(Rig.HostTexture(Extent));
            using var foreignTarget = other.GpuDevice.Factory.CreateFramebuffer(null, foreignTexture);
            using var rig = new Rig(gpu, Extent);
            var draw = Seas(rig.Scene);
            for (int step = 0; step < 3; step++) rig.Record(_ => draw(swell, step));
            if (refuse)
            {
                // The host target is refused in the last passes, after the kernels ran in the list.
                rig.Scene.Begin();
                draw(swell, 3);
                Assert.False(rig.TryRecordView(fault: null, host: foreignTarget, submitRefused: submitted));
            }
            rig.Record(_ => draw(swell, 3));
            var maps = OceanReferenceMaps.ToFloats(PairedOceanMaps.Recorded(rig.Scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP));
            var foam = MemoryMarshal.Cast<byte, float>(PairedOceanMaps.Recorded(rig.Scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM)).ToArray();
            rig.Close();
            return (maps, foam);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(RendererArm.Managed)]
    [InlineData(RendererArm.Native)]
    public void OnlyManagedDrainsTheDeviceForAnOcean(RendererArm renderer)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 48, (RendererKind)renderer);
        var draw = Seas(rig.Scene);
        for (int step = 0; step < 3; step++) rig.Record(_ => draw(new(0), step));
        const int Stretch = 4;
        Swell[] seas = [new(64), new(64, Seed: 4), new(128, 3)];
        for (int step = 0; step < seas.Length * Stretch; step++)
        {
            var before = rig.QueueWork();
            rig.Record(_ => draw(seas[step / Stretch], 3 + step));
            var after = rig.QueueWork();
            int since = step % Stretch;
            Assert.Equal(renderer == RendererArm.Managed && since == 0 ? 1 : 0, after.Drains - before.Drains);
            // Uploads and the barrier that retires a replaced spectrum are lists of their own that nothing waits for.
            if (since >= 2) Assert.Equal(1u, after.Submissions - before.Submissions);
        }
        rig.Close();
    }

    const float FoamGain = 6f, FoamBias = .9f, FoamDecay = .7f, OceanStep = 1f / 64f;

    static byte[] OceanState(Scene3D scene) => [.. PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP),
        .. PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM)];

    /// <summary>A sea on the clipmap and a still pond above it, at even steps of the wave time.</summary>
    static Action<Swell, int> Seas(Scene3D scene)
    {
        var water = scene.Post.Water;
        (water.GridMode, water.ClipmapCellSize, water.ClipmapRingCells) = (WaterGridMode.Clipmap, .25f, 8);
        (water.SwellAmplitude, water.SwellWavelength, water.FootprintSamples) = (.03f, 3f, 0f);
        var sea = water.SeaState = new WaterSeaState
        {
            WindSpeed = 5f, FetchKilometres = .6f, Choppiness = 1.2f, CascadeTileMetres = 9f, CascadeTileRatio = 3.3f,
            FoamGain = FoamGain, FoamJacobianBias = FoamBias, FoamDissipationPerSecond = FoamDecay,
        };
        var floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        var still = new WaterLook { WaveSource = WaterWaveSource.Procedural, SwellAmplitude = 0f };
        var at = scene.Camera.Target;
        return (swell, step) =>
        {
            water.WaveSource = swell.Points == 0 ? WaterWaveSource.Procedural : WaterWaveSource.FftOcean;
            (sea.CascadeResolution, sea.CascadeCount, sea.Seed) = (swell.Points, swell.Cascades, swell.Seed);
            scene.EffectTimeSeconds = 1f + step * OceanStep;
            scene.Draw(floor, Matrix4x4.CreateTranslation(at - 2f * Vector3.UnitY), new Color(.7f, .5f, .3f));
            scene.DrawWater(new WaterPlane(at.X, at.Y, at.Z, 3f));
            scene.DrawWater(new WaterPlane(at.X + 1f, at.Y + .2f, at.Z, .5f, look: still));
        };
    }
}
