using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

internal readonly record struct AuthoredHullMassProperties(float Volume, Vector3 Centre)
{
    internal static AuthoredHullMassProperties Measure(ConvexHullShape hull)
    {
        var surface = new AuthoredSupportScene(hull, Pose.Identity);
        R sixVolume = R.Zero;
        V moment = V.Zero;
        // Outward faces contribute signed tetrahedra from the authored origin.
        foreach (var face in surface.Faces)
        {
            V[] points = face.ExactVertices!;
            V a = points[0];
            for (int i = 1; i + 1 < points.Length; i++)
            {
                V b = points[i], c = points[i + 1];
                R sixTetraVolume = V.Dot(a, V.Cross(b, c));
                sixVolume += sixTetraVolume;
                moment += (a + b + c) * sixTetraVolume;
            }
        }
        if (sixVolume <= R.Zero)
            throw new ArgumentException("The authored hull must enclose positive volume.", nameof(hull));

        return new((sixVolume / new R(6, 1)).AsSingle(),
            (moment / (sixVolume * new R(4, 1))).AsSingle());
    }
}
