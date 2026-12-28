using System;
using System.Numerics;
using KhaozEngine.Render3D.Internal.Animation;
using Xunit;

namespace KhaozEngine.Tests.Render3D.Animation
{
    public class PortablePoseMathTests
    {
        // The portable slerp is a copy of the runtime's. With the runtime's own acos and sin it has to give the
        // runtime's bits, or the copy changes more than the two functions.
        [Fact]
        public void CopiedSlerpGivesTheRuntimeBitsWithTheRuntimeTrig()
        {
            Quaternion[] values = AnimationVectors.Quaternions(random: 60);
            foreach (Quaternion a in values)
                foreach (Quaternion b in values)
                    foreach (float t in AnimationVectors.Factors)
                    {
                        Quaternion expected = Quaternion.Slerp(a, b, t);
                        Quaternion actual = PoseMath.Slerp<RuntimeTrig>(a, b, t);
                        Assert.Equal(Bits(expected), Bits(actual));
                    }
        }

        static (int, int, int, int) Bits(Quaternion q) => (BitConverter.SingleToInt32Bits(q.X),
            BitConverter.SingleToInt32Bits(q.Y), BitConverter.SingleToInt32Bits(q.Z), BitConverter.SingleToInt32Bits(q.W));
    }
}
