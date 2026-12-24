using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The maps of the FFT ocean as a direct sum over the baked spectrum, and the readback they are held against.</summary>
internal static class OceanReferenceMaps
{
    internal sealed class Reference
    {
        public float[] Height = Array.Empty<float>();
        public float[] DisplacementX = Array.Empty<float>();
        public float[] DisplacementZ = Array.Empty<float>();
        public float[] SlopeX = Array.Empty<float>();
        public float[] SlopeZ = Array.Empty<float>();
        public float[] Jacobian = Array.Empty<float>();
    }

    /// <summary>Evolves the same baked spectrum as the Slang row kernel for one cascade.</summary>
    internal static Vector2[] EvolvedSpectrum(WaterSeaState sea, int cascade, float time)
    {
        int resolution = sea.CascadeResolution;
        var h0 = new Vector4[resolution * resolution];
        OceanSpectrum.BuildInitialSpectrum(sea, cascade, resolution, h0);
        float tile = OceanSpectrum.TileMetres(cascade, sea.CascadeTileMetres, sea.CascadeTileRatio);
        float dk = 2f * MathF.PI / tile;

        var evolved = new Vector2[resolution * resolution];
        for (int row = 0; row < resolution; row++)
        {
            for (int col = 0; col < resolution; col++)
            {
                float kx = (col - resolution * 0.5f) * dk, kz = (row - resolution * 0.5f) * dk;
                float k = MathF.Sqrt(kx * kx + kz * kz);
                if (k < 1e-6f) continue;
                float omega = OceanSpectrum.Dispersion(k, sea.DepthMetres);
                float cw = MathF.Cos(omega * time), sw = -MathF.Sin(omega * time);
                Vector4 h = h0[row * resolution + col];
                evolved[row * resolution + col] = Mul(new Vector2(h.X, h.Y), new Vector2(cw, sw))
                                       + Mul(new Vector2(h.Z, h.W), new Vector2(cw, -sw));
            }
        }
        return evolved;
    }

    /// <summary>Directly sums the evolved spectrum for each requested texel and output channel.</summary>
    internal static Reference ReferenceMaps(WaterSeaState sea, int cascade, float time, int[]? texels = null)
    {
        int resolution = sea.CascadeResolution;
        texels ??= Enumerable.Range(0, resolution * resolution).ToArray();
        Vector2[] spectrum = EvolvedSpectrum(sea, cascade, time);
        float tile = OceanSpectrum.TileMetres(cascade, sea.CascadeTileMetres, sea.CascadeTileRatio);
        float dk = 2f * MathF.PI / tile;
        float lambda = sea.Choppiness;

        var r = new Reference
        {
            Height = new float[texels.Length],
            DisplacementX = new float[texels.Length],
            DisplacementZ = new float[texels.Length],
            SlopeX = new float[texels.Length],
            SlopeZ = new float[texels.Length],
            Jacobian = new float[texels.Length],
        };

        for (int at = 0; at < texels.Length; at++)
        {
            int px = texels[at] % resolution;
            int pz = texels[at] / resolution;
            double h = 0, dx = 0, dz = 0, sx = 0, sz = 0, jxx = 0, jzz = 0, jxz = 0;
            for (int row = 0; row < resolution; row++)
            {
                for (int col = 0; col < resolution; col++)
                {
                    Vector2 c = spectrum[row * resolution + col];
                    if (c.X == 0f && c.Y == 0f) continue;
                    double kx = (col - resolution * 0.5) * dk, kz2 = (row - resolution * 0.5) * dk;
                    double k = Math.Sqrt(kx * kx + kz2 * kz2);
                    if (k < 1e-6) continue;

                    double ang = 2.0 * Math.PI * ((double)col * px + (double)row * pz) / resolution;
                    double ca = Math.Cos(ang), sa = Math.Sin(ang);
                    // Each field is a real projection of the evolved spectrum or its quarter turn.
                    double re = c.X * ca - c.Y * sa;
                    double im = c.X * sa + c.Y * ca;

                    h += re;
                    dx += (kx / k) * im;
                    dz += (kz2 / k) * im;
                    sx += -kx * im;
                    sz += -kz2 * im;
                    jxx += (kx * kx / k) * re;
                    jzz += (kz2 * kz2 / k) * re;
                    jxz += (kx * kz2 / k) * re;
                }
            }

            double sign = ((px + pz) % 2 == 0) ? 1.0 : -1.0;
            r.Height[at] = (float)(h * sign);
            r.DisplacementX[at] = (float)(dx * sign * lambda);
            r.DisplacementZ[at] = (float)(dz * sign * lambda);
            r.SlopeX[at] = (float)(sx * sign);
            r.SlopeZ[at] = (float)(sz * sign);
            double a = 1.0 + lambda * jxx * sign;
            double b = 1.0 + lambda * jzz * sign;
            double c2 = lambda * jxz * sign;
            r.Jacobian[at] = (float)(a * b - c2 * c2);
        }
        return r;
    }

    static Vector2 Mul(Vector2 a, Vector2 b) => new(a.X * b.X - a.Y * b.Y, a.X * b.Y + a.Y * b.X);

    internal static float[] Sample(float[] rgba, int channel, int[] texels)
        => [.. texels.Select(texel => rgba[texel * 4 + channel])];

    /// <summary>Compare a produced channel against the reference, scaled to the channel's own magnitude. The
    /// tolerance is set by the map format: rgba16f carries an 11-bit significand, so about 5e-4 of relative
    /// error before anything the kernels do is even considered.</summary>
    internal static void AssertClose(float[] expected, float[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        float scale = 0f;
        foreach (float v in expected) scale = MathF.Max(scale, MathF.Abs(v));
        float tolerance = MathF.Max(5e-3f * scale, 1e-5f);

        float worst = 0f;
        int worstAt = -1;
        for (int i = 0; i < expected.Length; i++)
        {
            float d = MathF.Abs(expected[i] - actual[i]);
            if (d > worst) { worst = d; worstAt = i; }
        }
        Assert.True(worst <= tolerance,
            $"{what}: worst error {worst} > tolerance {tolerance} at texel {worstAt} " +
            $"(expected {expected[worstAt]}, got {actual[worstAt]}; channel peak {scale})");
    }

    /// <summary>Holds the two layers of a cascade, read back at every texel, to the direct sum at <paramref name="texels"/>.</summary>
    internal static void AssertCascade(WaterSeaState sea, int cascade, float time, int[] texels, float[] displacement, float[] derivatives)
    {
        Reference expected = ReferenceMaps(sea, cascade, time, texels);
        AssertClose(expected.Height, Sample(displacement, 1, texels), "height");
        AssertClose(expected.DisplacementX, Sample(displacement, 0, texels), "x displacement");
        AssertClose(expected.DisplacementZ, Sample(displacement, 2, texels), "z displacement");
        AssertClose(expected.SlopeX, Sample(derivatives, 0, texels), "x slope");
        AssertClose(expected.SlopeZ, Sample(derivatives, 1, texels), "z slope");
        AssertClose(expected.Jacobian, Sample(derivatives, 3, texels), "jacobian");
    }

    /// <summary>One array layer of an rgba16f texture as floats, row-major, 4 per texel.</summary>
    internal static float[] ReadLayer(IGpuDevice device, IGpuTexture source, uint layer) => ToFloats(ReadSubresource(device, source, 0, layer));

    internal static float[] ToFloats(ReadOnlySpan<byte> texels)
    {
        var values = new float[texels.Length / 2];
        for (int i = 0; i < values.Length; i++) values[i] = (float)BitConverter.ToHalf(texels[(i * 2)..]);
        return values;
    }

    internal static byte[] ReadSubresource(IGpuDevice device, IGpuTexture source, uint level, uint layer)
    {
        uint side = source.Width >> (int)level;
        int row = (int)side * 8;
        using IGpuTexture staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            side, side, GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.Staging));
        using (IGpuCommandList commands = device.Factory.CreateCommandList())
        {
            using (GpuRecording.Open(device, commands, nameof(OceanReferenceMaps)))
                commands.CopyTextureSubresource(source, level, layer, staging, side, side);
            device.Submit(commands);
            device.WaitForIdle();
        }
        var texels = new byte[row * side];
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            for (int y = 0; y < side; y++) Marshal.Copy(map.Data + (int)(y * map.RowPitch), texels, y * row, row);
        }
        finally
        {
            device.Unmap(staging);
        }
        return texels;
    }
}
