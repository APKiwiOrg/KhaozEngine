using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.ContactScenario;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class PropFaceContactScenarioTests
{
    public static IEnumerable<object[]> PropFaceRows() =>
        from ground in new[] { "box", "mesh" }
        from hz in new[] { 30, 60 }
        select new object[] { ground, hz };

    // At the apex the face is above the feet, so no descending substep finds steep support to start a slide, and the
    // body falls along the face to the toe.
    [Theory]
    [MemberData(nameof(PropFaceRows))]
    public void HeldRunJumpIntoAFiftyDegreePropFaceFallsAlongIt(string ground, int hz)
    {
        const float Degrees = 50;
        float angle = Degrees * MathF.PI / 180;
        using Ground g = Make(ground, v => RisingFace(v, Degrees, 0, 6), Abyss, (_, _) => Vector3.UnitY);
        float dt = 1f / hz;
        // The shell's lowest hemisphere clears the face plane by the skin.
        float start = ((Tuning.StepHeight + Tuning.CapsuleRadius) * MathF.Cos(angle) - Tuning.CapsuleRadius -
            ShellMotion.ContactSkin) / MathF.Sin(angle) - HalfSkin;
        double apex = (double)Tuning.JumpSpeed * Tuning.JumpSpeed / (2 * Tuning.Gravity);

        const int Ticks = 1800, Settled = Ticks / 10, Half = Settled + (Ticks - Settled) / 2;
        MoveState s = Standing(new Vector3(start, 0, 0));
        int jumps = 0;
        double firstMax = double.NegativeInfinity, secondMax = double.NegativeInfinity;
        for (int tick = 0; tick < Ticks; tick++)
        {
            s = g.Step(s, Vector2.UnitX, true, true, dt, Tuning);
            Vector3 feet = Feet(s);
            if (s.VerticalVelocity == Tuning.JumpSpeed) jumps++;
            if (Footed(s) && !(feet.X <= start + HalfSkin && feet.X >= -2 * Tuning.CapsuleRadius &&
                feet.Y <= HalfSkin))
                Assert.Fail($"tick {tick} has footing away from the toe: {Show(s)}");
            if (!(feet.Y >= -Tuning.StepHeight)) Assert.Fail($"tick {tick} dipped past StepHeight: {Show(s)}");
            if (!(feet.Y <= apex)) Assert.Fail($"tick {tick} rose past a free jump's apex {apex}: {Show(s)}");
            if (tick < Settled) continue;
            if (tick < Half) firstMax = Math.Max(firstMax, feet.Y);
            else secondMax = Math.Max(secondMax, feet.Y);
        }
        double hops = Ticks * dt * Tuning.Gravity / (2 * Tuning.JumpSpeed);
        if (!(jumps >= hops / 2)) Assert.Fail($"only {jumps} jumps against {hops:F1} free hops");
        if (!(secondMax <= firstMax + 0.02)) Assert.Fail($"the cycle ratcheted: first {firstMax}, second {secondMax}");
    }
}
