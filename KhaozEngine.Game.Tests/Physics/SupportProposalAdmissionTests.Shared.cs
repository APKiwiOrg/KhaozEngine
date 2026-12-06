using System;
using System.Numerics;
using BepuPhysics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;

namespace KhaozEngine.Tests.Physics;

// Linked into KhaozEngine.FloatingPoint.Tests, where SupportProposalAdmissionFloatingPointTests checks admission under
// changed floating point controls, so the check stays single-sourced without its default tests.
public sealed partial class SupportProposalAdmissionTests
{
    internal static bool Check(Pose pose)
    {
        bool expected = BepuInstalledPose.TryCreateSupport(new RigidPose(pose.Position, pose.Orientation), out _);
        bool actual = SupportProposalAdmission.Admits(pose);
        Assert.Equal(expected, actual);
        Assert.Equal(AuthoredDomain(pose), actual);
        return actual;
    }

    static bool AuthoredDomain(in Pose pose)
    {
        Vector3 p = pose.Position;
        Quaternion q = pose.Orientation;
        if (!Position(p.X) || !Position(p.Y) || !Position(p.Z) ||
            !float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
            return false;

        BigInteger norm = SquareUnits(q.X) + SquareUnits(q.Y) + SquareUnits(q.Z) + SquareUnits(q.W);
        BigInteger one = BigInteger.One << 298;
        BigInteger tolerance = BigInteger.One << 278;
        return BigInteger.Abs(norm - one) <= tolerance;

        static bool Position(float value) => value is >= -2048 and <= 2048;

        // Binary32 values are integer multiples of 2^-149.
        static BigInteger SquareUnits(float value)
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            int exponent = (int)((bits >> 23) & 0xff);
            ulong mantissa = bits & 0x7fffff;
            if (exponent != 0) mantissa |= 0x800000;
            return new BigInteger(mantissa * mantissa) << (2 * Math.Max(0, exponent - 1));
        }
    }
}
