using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal readonly struct DescentHeightPlane
{
    readonly DescentNumber _x, _z, _height, _slopeX, _slopeZ;

    internal DescentHeightPlane(ReadOnlySpan<PhysicsEvidencePoint> points)
    {
        var a = points[0];
        var b = points[1];
        var c = points[2];
        _x = new(a.X);
        _z = new(a.Z);
        _height = new(a.Y);
        var ux = new DescentNumber(b.X) - _x;
        var uz = new DescentNumber(b.Z) - _z;
        var uy = new DescentNumber(b.Y) - _height;
        var vx = new DescentNumber(c.X) - _x;
        var vz = new DescentNumber(c.Z) - _z;
        var vy = new DescentNumber(c.Y) - _height;
        var determinant = ux * vz - uz * vx;
        if (determinant.Sign == 0) throw new DivideByZeroException();
        _slopeX = (uy * vz - uz * vy) / determinant;
        _slopeZ = (ux * vy - uy * vx) / determinant;
    }

    internal DescentNumber At(DescentPoint point)
    {
        var height = _height;
        if (_slopeX.Sign != 0) height += _slopeX * (point.X - _x);
        if (_slopeZ.Sign != 0) height += _slopeZ * (point.Z - _z);
        return height;
    }
}
