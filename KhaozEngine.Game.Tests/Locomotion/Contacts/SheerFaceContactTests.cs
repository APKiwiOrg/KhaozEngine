using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.ContactScenario;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class SheerFaceBoxWalk30ContactTests
{
    [Theory]
    [InlineData("box", 30, false, false)]
    [InlineData("box", 30, false, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceBoxRun30ContactTests
{
    [Theory]
    [InlineData("box", 30, true, false)]
    [InlineData("box", 30, true, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceBoxWalk60ContactTests
{
    [Theory]
    [InlineData("box", 60, false, false)]
    [InlineData("box", 60, false, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceBoxRun60ContactTests
{
    [Theory]
    [InlineData("box", 60, true, false)]
    [InlineData("box", 60, true, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceMeshWalk30ContactTests
{
    [Theory]
    [InlineData("mesh", 30, false, false)]
    [InlineData("mesh", 30, false, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceMeshRun30ContactTests
{
    [Theory]
    [InlineData("mesh", 30, true, false)]
    [InlineData("mesh", 30, true, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceMeshWalk60ContactTests
{
    [Theory]
    [InlineData("mesh", 60, false, false)]
    [InlineData("mesh", 60, false, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

public class SheerFaceMeshRun60ContactTests
{
    [Theory]
    [InlineData("mesh", 60, true, false)]
    [InlineData("mesh", 60, true, true)]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);
}

internal static class SheerFaceContactScenario
{
    internal static void AssertHeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum)
    {
        const float Grade = 5;
        float degrees = MathF.Atan(Grade) * 180 / MathF.PI, angle = MathF.Atan(Grade);
        Vector3 faceNormal = RisingNormal(Grade);
        using Ground g = Make(ground, v => RisingFace(v, degrees, 0, 6),
            (x, _) => x < 0 ? 0 : Grade * x, (x, _) => x < 0 ? Vector3.UnitY : faceNormal);
        MoveTuning tuning = Tuning with { AirMomentum = momentum };
        float dt = 1f / hz;
        // A prop face meets the shell first, so a prop body starts where the shell's lowest hemisphere clears it.
        float start = g.IsTerrain
            ? -0.05f
            : ((tuning.StepHeight + tuning.CapsuleRadius) * MathF.Cos(angle) - tuning.CapsuleRadius -
                ShellMotion.ContactSkin) / MathF.Sin(angle) - HalfSkin;
        // The air pass lands only within StepHeight of the feet, which bounds a rise above the jump's ballistic reach.
        double ceiling = (double)tuning.JumpSpeed * tuning.JumpSpeed / (2 * tuning.Gravity) + tuning.StepHeight + 0.05;

        const int Ticks = 3000, Settled = Ticks / 10, Half = Settled + (Ticks - Settled) / 2;
        MoveState s = Standing(new Vector3(start, 0, 0));
        int jumps = 0;
        double firstMax = double.NegativeInfinity, secondMax = double.NegativeInfinity;
        for (int tick = 0; tick < Ticks; tick++)
        {
            s = g.Step(s, Vector2.UnitX, run, true, dt, tuning);
            Vector3 feet = Feet(s);
            if (s.VerticalVelocity == tuning.JumpSpeed) jumps++;
            if (Footed(s) && !(Math.Abs(feet.Y) <= HalfSkin && feet.X <= HalfSkin))
                Assert.Fail($"tick {tick} has footing off the floor: {Show(s)}");
            if (!(feet.Y <= ceiling)) Assert.Fail($"tick {tick} rose past {ceiling}: {Show(s)}");
            if (tick < Settled) continue;
            if (tick < Half) firstMax = Math.Max(firstMax, feet.Y);
            else secondMax = Math.Max(secondMax, feet.Y);
        }
        // A free hop from the floor lasts 2 JumpSpeed / g. The cycle must at least manage one hop in two.
        double hops = Ticks * dt * tuning.Gravity / (2 * tuning.JumpSpeed);
        if (!(jumps >= hops / 2)) Assert.Fail($"only {jumps} jumps against {hops:F1} free hops");
        if (!(secondMax <= firstMax + 0.02)) Assert.Fail($"the cycle ratcheted: first {firstMax}, second {secondMax}");
    }
}
