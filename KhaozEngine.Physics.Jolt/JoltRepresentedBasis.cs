using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal static class JoltRepresentedBasis
{
    // Matches the separate binary32 operations of Jolt 5.7 Mat44::sRotation.
    internal static RepresentedBasis From(Quaternion q)
    {
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        float tx = x + x, ty = y + y, tz = z + z;
        return new(new((1 - ty * y) - tz * z, tx * y + tz * w, tx * z - ty * w),
            new(tx * y - tz * w, (1 - tz * z) - tx * x, ty * z + tx * w),
            new(tx * z + ty * w, ty * z - tx * w, (1 - tx * x) - ty * y));
    }
}
