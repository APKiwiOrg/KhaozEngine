using System;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Render3D;

internal static class WaterOpticsSubnormalBed
{
    // A mutable field keeps the JIT from folding the depth through the thread's flush setting.
    private static int s_depthBits = 1;

    internal static WaterOpticsTriangle[] Triangles()
    {
        float depth = BitConverter.Int32BitsToSingle(s_depthBits);
        return [new(Vector3.Zero, Vector3.UnitX, new(1, 0, 1)), new(new(0, depth, 0), new(1, depth, 1), new(0, depth, 1))];
    }
}
