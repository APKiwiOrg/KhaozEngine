using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class WaterOpticsTriangleGpuTests(ITestOutputHelper output)
{
    [GpuFact]
    public void BothDiagonalsSignedDepthAndFinalBinsMatchOriginalGeometry()
    {
        foreach (float size in new[] { 2f, 30f, 100f })
            foreach (bool high in new[] { false, true })
                foreach (bool reverse in new[] { false, true })
                {
                    var a = new Vector3(0, -.02f, 0);
                    var b = new Vector3(size, .98f, 0);
                    var c = new Vector3(size, -.02f, size);
                    var d = new Vector3(0, .98f, size);
                    WaterOpticsTriangle[] triangles = high ? [new(a, b, c), new(a, c, d)] : [new(a, b, d), new(b, c, d)];
                    if (reverse) Array.Reverse(triangles);
                    Vector2[] points = [new(0,0), new(size,0), new(size,size), new(0,size), new(size/2),
                new(size*.75f,size*.25f), new(size*.25f,size*.75f),
                new(float.BitDecrement(size/2),size/2), new(float.BitIncrement(size/2),size/2),
                new(float.BitDecrement(size),size), new(size,float.BitDecrement(size))];
                    VerifyGeometry($"diagonal-{size}-{high}-{reverse}", size, 1024, 1, triangles, points);
                }
    }

    [GpuFact]
    public void ArbitraryVerticesThreeWayAndTJunctionHaveExactClosedContainment()
    {
        var a = new Vector3(0, 0, 0);
        var b = new Vector3(2, 1, 0);
        var c = new Vector3(2, 2, 2);
        var d = new Vector3(0, 1, 2);
        var p = new Vector3(.7f, .3f, 1.1f);
        WaterOpticsTriangle[] fan = [new(a, b, p), new(b, c, p), new(c, d, p), new(d, a, p)];
        Vector2[] probes = [new(p.X,p.Z), new(float.BitDecrement(p.X),p.Z),
            new(float.BitIncrement(p.X),p.Z), new(p.X,float.BitDecrement(p.Z)),
            new(p.X,float.BitIncrement(p.Z)), new(.2f,.8f), new(1.7f,1.4f), new(0,2), new(2,2)];
        VerifyGeometry("interior-fan", 2, 3, 5, fan, probes);
        Array.Reverse(fan);
        VerifyGeometry("interior-fan-reversed", 2, 3, 5, fan, probes);
        var mid = new Vector3(1, 1, 1);
        WaterOpticsTriangle[] junction = [new(a, b, c), new(a, mid, d), new(mid, c, d)];
        VerifyGeometry("t-junction", 2, 3, 5, junction,
            [new(1, 1), new(float.BitDecrement(1), 1), new(float.BitIncrement(1), 1), new(.5f, .5f), new(1.5f, 1.5f)]);
        Array.Reverse(junction);
        VerifyGeometry("t-junction-reversed", 2, 3, 5, junction,
            [new(1, 1), new(float.BitDecrement(1), 1), new(float.BitIncrement(1), 1)]);
        VerifyGeometry("bin-boundaries", 2, 3, 5, fan,
            [new(2f/3,.4f),new(float.BitDecrement(2f/3),.4f),new(float.BitIncrement(2f/3),.4f),
             new(2f/3,float.BitDecrement(.4f)),new(2f/3,float.BitIncrement(.4f))]);
        var three = new Vector3(1.1f, .3f, .7f);
        WaterOpticsTriangle[] threeWay = [new(a, b, three), new(b, c, three), new(c, a, three)];
        VerifyGeometry("three-way", 2, 3, 5, threeWay,
            [new(three.X, three.Z), new(float.BitDecrement(three.X), three.Z),
             new(float.BitIncrement(three.X), three.Z), new(three.X, float.BitDecrement(three.Z)),
             new(three.X, float.BitIncrement(three.Z))], new(new(1, .5f), new(1.25f, .75f)));
    }

    [GpuFact]
    public void ThirtyTwoCandidatesReachTheLastOrdinalInEitherSourceOrder()
    {
        var triangles = new List<WaterOpticsTriangle>();
        for (int i = 0; i < 16; i++)
        {
            float lo = i / 16f, hi = (i + 1) / 16f;
            float near = 30 + (i & 1), far = 30 + ((i + 1) & 1);
            triangles.Add(new(new(lo, near, 0), new(hi, far, 0), new(hi, far, 1)));
            triangles.Add(new(new(lo, near, 0), new(hi, far, 1), new(lo, near, 1)));
        }
        Vector2[] points = [new(31f / 32, .99f), new(.01f, .01f), new(.5f), new(0, 0), new(1, 1)];
        VerifyGeometry("maximum-occupancy", 1, 1, 1, triangles.ToArray(), points);
        triangles.Reverse();
        VerifyGeometry("maximum-occupancy-reversed", 1, 1, 1, triangles.ToArray(), points);
    }

    [GpuFact]
    public void FinalAtlasTexelAndClosedBinEdgeDoNotTurnOutsidePointsIntoHits()
    {
        WaterOpticsTriangle[] triangles = [new(new(0, 2, 0), new(1, 2, 0), new(1, 2, 1)),
            new(new(0, 2, 0), new(1, 2, 1), new(0, 2, 1))];
        var field = new WaterOpticsTriangleField(Vector2.One, 497, 1, triangles, [new(Vector2.Zero, Vector2.One)]);
        Assert.Equal(1024, field.TextureWidth);
        Assert.Equal(2, field.TextureHeight);
        Assert.Equal(2048, (int)field.AtlasScalars[8]);
        uint[] values = Capture("final-atlas-texel", field,
            [new(1, 1, 1, 3), new(float.BitIncrement(1), .5f, 1, 3), new(1, float.BitIncrement(1), 1, 3)]);
        Assert.Equal(1u, values[0]);
        Assert.Equal(2f, BitConverter.UInt32BitsToSingle(values[1]));
        Assert.Equal(0u, values[8]);
        Assert.Equal(0u, values[16]);
    }

    [GpuFact]
    public void ExactPredicatesHandleProductsOutsideNativeFloatRange()
    {
        foreach (float size in new[] { 1E-30f, 1E30f })
        {
            WaterOpticsTriangle[] triangles = [new(new(0,30,0),new(size,30,0),new(size,30,size)),
                new(new(0,30,0),new(size,30,size),new(0,30,size))];
            VerifyGeometry($"exponent-range-{size}", size, 3, 5, triangles,
                [new(0,0),new(size/2),new(float.BitDecrement(size/2),size/2),
                 new(float.BitIncrement(size/2),size/2),new(size,size)]);
            var field = new WaterOpticsTriangleField(new(size), 3, 5, triangles, [new(Vector2.Zero, new(size))]);
            uint[] outside = Capture($"exponent-misses-{size}", field,
                [new(float.BitIncrement(size), size / 2, 1, 3), new(size / 2, float.BitIncrement(size), 1, 3)]);
            Assert.Equal(0u, outside[0]);
            Assert.Equal(0u, outside[8]);
        }
    }

    [GpuFact]
    public void RepresentativeDepthsMatchDoubleRayAndMissStatusIsIndependentOfSignedDepth()
    {
        foreach (float depth in new[] { -1f, 0f, 2f, 30f, 100f })
        {
            WaterOpticsTriangle[] triangles =
                [new(new(0,depth,0),new(2,depth+.0078125f,0),new(2,depth+.0234375f,2)),
                 new(new(0,depth,0),new(2,depth+.0234375f,2),new(0,depth+.015625f,2))];
            VerifyGeometry($"signed-depth-{depth}", 2, 2, 3, triangles,
                [new(0, 0), new(.5f, 1.5f), new(2, 2), new(2, 0)]);
        }
        WaterOpticsTriangle[] island = [new(new(.25f, -1, .25f), new(.75f, -1, .25f), new(.25f, -1, .75f))];
        var field = new WaterOpticsTriangleField(Vector2.One, 1, 1, island, [new(new(.25f), new(.375f))]);
        uint[] values = Capture("explicit-miss", field, [new(.3f, .3f, 1, 1), new(.9f, .9f, 1, 1)]);
        Assert.Equal(1u, values[0]);
        Assert.Equal(-1f, BitConverter.UInt32BitsToSingle(values[1]));
        Assert.Equal(0u, values[8]);
    }

    [GpuFact]
    public void IntegerBinary32OperationsPreserveNearestEvenIncludingDivisionAndSubnormals()
    {
        float tiny = BitConverter.UInt32BitsToSingle(1);
        Vector2[] operands = [new(1,3),new(1,10),new(7,11),new(100,30),new(-1,3),
            new(1,float.BitIncrement(1)),new(float.BitDecrement(1),float.BitIncrement(1)),
            new(1,-float.BitDecrement(1)),new(1,-float.BitIncrement(1)),
            new(tiny,1),new(tiny,2),new(tiny*3,2),new(1.17549435E-38f,2),
            new(1.17549435E-38f,-float.BitDecrement(1.17549435E-38f)),
            new(float.MaxValue,2),new(float.MaxValue,-float.MaxValue),new(-0f,1),new(0,-1)];
        WaterOpticsTriangle[] triangles = [new(new(0,0,0),new(2,0,0),new(2,0,2)),
            new(new(0,0,0),new(2,0,2),new(0,0,2))];
        var field = new WaterOpticsTriangleField(new(2), 1, 1, triangles, [new(Vector2.Zero, new(2))]);
        uint[] values = Capture("binary32", field, operands.Select(p => new Vector4(1, 1, p.X, p.Y)).ToArray());
        for (int i = 0; i < operands.Length; i++)
        {
            float a = operands[i].X, b = operands[i].Y;
            AssertBits(a + b, values[8 * i + 2], i, "add");
            AssertBits(a - b, values[8 * i + 3], i, "subtract");
            AssertBits(a * b, values[8 * i + 4], i, "multiply");
            if (b != 0) AssertBits(a / b, values[8 * i + 5], i, "divide");
        }
    }

    [GpuFact]
    public void WaterFragmentHelperClampsSignedDepthOnlyAfterDisplacementAndReferenceHeight()
    {
        foreach (float origin in new[] { 0f, 16384f })
        {
            float[] depths = CapturePhysical(origin);
            Assert.Equal(new float[] { 0, 1, 0, 2 }, depths);
        }
    }

    float[] CapturePhysical(float origin, WaterOpticsTriangleField? field = null, Vector4[]? queries = null,
        Vector4? rectangle = null, string? evidenceName = null)
    {
        field ??= KhaozEngine.Tests.Render3D.WaterOpticsTriangleResourceTests.Field();
        queries ??= [new(origin + .25f, -origin + .25f, 3, 999),
            new(origin + .5f, -origin + .5f, 5, 999),
            new(origin + 1.5f, -origin + 1.5f, 2, 999), new(origin + 2, -origin + 2, 6, 999)];
        uint[] words = Capture(evidenceName ?? $"physical-{origin}", field, queries, rectangle ?? new(origin, -origin, .5f, .5f),
            physical: true);
        return Array.ConvertAll(words, BitConverter.UInt32BitsToSingle);
    }

    void AssertBits(float expected, uint actual, int probe, string operation) => Assert.True(
        BitConverter.SingleToUInt32Bits(expected) == actual,
        $"{operation} probe {probe}: expected 0x{BitConverter.SingleToUInt32Bits(expected):X8}, got 0x{actual:X8}");

    void VerifyGeometry(string name, float size, int columns, int rows, WaterOpticsTriangle[] triangles, Vector2[] points,
        WaterOpticsRectangle? certificate = null)
    {
        var field = new WaterOpticsTriangleField(new(size), columns, rows, triangles,
            [certificate ?? new(Vector2.Zero, new(size))]);
        uint[] actual = Capture(name, field, points.Select(p => new Vector4(p, 1, 3)).ToArray());
        for (int i = 0; i < points.Length; i++)
        {
            Assert.True(actual[8 * i] == 1, $"{name} missed original-geometry point {points[i]}");
            double expected = RayDepth(triangles, points[i]);
            float depth = BitConverter.UInt32BitsToSingle(actual[8 * i + 1]);
            Assert.True(Math.Abs(depth - expected) <= .0001,
                $"{name} at {points[i]}: depth {depth:R}, original triangle ray {expected:R}");
        }
    }

    // Original binary32 vertices lifted to binary64. Never reads packed data or the CPU packed sampler.
    static double RayDepth(WaterOpticsTriangle[] triangles, Vector2 p)
    {
        foreach (WaterOpticsTriangle t in triangles)
        {
            double dx = (double)t.B.X - t.A.X, dz = (double)t.B.Z - t.A.Z;
            double ex = (double)t.C.X - t.A.X, ez = (double)t.C.Z - t.A.Z;
            double px = (double)p.X - t.A.X, pz = (double)p.Y - t.A.Z;
            double det = dx * ez - dz * ex;
            double b = (px * ez - pz * ex) / det, c = (dx * pz - dz * px) / det;
            if (b < 0 || c < 0 || b + c > 1) continue;
            return t.A.Y + b * ((double)t.B.Y - t.A.Y) + c * ((double)t.C.Y - t.A.Y);
        }
        throw new InvalidOperationException("Original-geometry ray missed a test point.");
    }

    uint[] Capture(string name, WaterOpticsTriangleField field, Vector4[] queries, Vector4? rectangle = null,
        bool physical = false, string? probe = null)
    {
        Assert.InRange(queries.Length, 1, 128);
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = gpu.GpuDevice;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 2);
        using var resources = new WaterOpticsResources(device, retired);
        WaterOpticsHandle handle = resources.LoadTriangles(field);
        var uniforms = new Vector4[130];
        uniforms[0] = rectangle ?? new(0, 0, 1 / field.Size.X, 1 / field.Size.Y);
        uniforms[1] = new(physical ? 3 : 0, 2, field.TextureWidth, field.TextureHeight);
        queries.CopyTo(uniforms, 2);
        using IGpuBuffer input = device.Factory.CreateBuffer(new GpuBufferDescription(130 * 16, GpuBufferUsage.UniformBuffer));
        device.UpdateBuffer(input, 0, uniforms);
        var elapsed = Stopwatch.StartNew();
        var values = WaterOpticsReadback.Read(device, probe ?? (physical ? "waterOptics.physical" : "waterOptics.field"),
            queries.Length * (physical ? 1 : 8), input, resources.Resolve(handle).Texture);
        elapsed.Stop();
        if (WaterOpticsReadback.EvidenceDirectory(device.Backend.ToString()) is { } directory)
            File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new
            {
                device.Backend,
                device.Capabilities.DeviceName,
                field.MaximumBinOccupancy,
                field.TextureBytes,
                Queries = queries.Select(q => new[] { q.X, q.Y }).ToArray(),
                Values = values,
                DrawAndReadbackMilliseconds = elapsed.Elapsed.TotalMilliseconds,
            }));
        output.WriteLine($"{name}: {device.Backend}, K={field.MaximumBinOccupancy}, {queries.Length} queries, {elapsed.Elapsed.TotalMilliseconds:F3} ms draw and readback");
        return values;
    }
}
