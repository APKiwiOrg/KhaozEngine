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

public class ContactScenarioTests
{
    public static IEnumerable<object[]> SheerFaceRows()
    {
        foreach (int hz in new[] { 30, 60 })
            foreach (bool run in new[] { false, true })
                foreach (bool momentum in new[] { false, true })
                    yield return ["terrain", hz, run, momentum];
    }

    [Theory]
    [MemberData(nameof(SheerFaceRows))]
    public void HeldJumpNeverClimbsASheerFace(string ground, int hz, bool run, bool momentum) =>
        SheerFaceContactScenario.AssertHeldJumpNeverClimbsASheerFace(ground, hz, run, momentum);

    // The top is level for x at most 0. A 0.15 lip drops onto a face falling to +X at 2:1, 63.4 degrees, through 3 m to
    // a pit. Terrain starts on the edge, a prop body where its foot disc still overlaps the top by a centimetre. The
    // first tick walks at 6 m/s, so at 60 Hz it ends 0.1 further with the support under the disc about 0.35 below the
    // top: the legacy repro's drop, inside StepHeight. At 30 Hz the drop is deeper. Coyote time is zero and the jump is
    // pressed on that tick, so only footing on the face could launch it. The crossing tick is neither footed nor
    // launched, no tick is footed anywhere but the top or the pit, and the body ends on the pit past the face.
    public static IEnumerable<object[]> Rates() =>
        from ground in new[] { "terrain", "box", "mesh" }
        from hz in new[] { 30, 60 }
        select new object[] { ground, hz };

    [Theory]
    [MemberData(nameof(Rates))]
    public void LipOntoSteepFaceNeverSeats(string ground, int hz)
    {
        const float Lip = 0.15f, Gradient = 2, Depth = 3;
        float degrees = MathF.Atan(Gradient) * 180 / MathF.PI, run = Depth / Gradient, pitY = -Lip - Depth;
        Vector3 faceNormal = Vector3.Normalize(new Vector3(Gradient, 1, 0));
        using Ground g = Make(ground, v => LipOntoFace(v, 0, Lip, degrees, Depth),
            (x, _) => x <= 0 ? 0 : x < run ? -Lip - Gradient * x : pitY,
            (x, _) => x > 0 && x < run ? faceNormal : Vector3.UnitY);
        MoveTuning tuning = Tuning with { CoyoteTime = 0 };
        float dt = 1f / hz;
        MoveState s = Standing(new Vector3(g.IsTerrain ? 0 : FootRadius - 0.01f, 0, 0));

        s = g.Step(s, Vector2.UnitX, false, true, dt, tuning);
        if (!(Feet(s).X > (g.IsTerrain ? 0 : FootRadius)))
            Assert.Fail($"the crossing tick never left the top: {Show(s)}");
        if (s.Grounded) Assert.Fail($"the crossing tick seated on the face: {Show(s)}");
        if (s.SupportGranted) Assert.Fail($"the crossing tick granted support on the face: {Show(s)}");
        if (!(s.VerticalVelocity <= 0)) Assert.Fail($"the crossing tick launched: {Show(s)}");

        for (int tick = 1; tick < 2 * hz; tick++)
        {
            s = g.Step(s, Vector2.UnitX, false, false, dt, tuning);
            if (!(s.VerticalVelocity <= 0)) Assert.Fail($"tick {tick} launched: {Show(s)}");
            if (Footed(s) && !(Math.Abs(Feet(s).Y - pitY) <= HalfSkin))
                Assert.Fail($"tick {tick} found footing off the pit: {Show(s)}");
        }
        if (!s.Grounded) Assert.Fail($"the body never reached the pit: {Show(s)}");
        if (!(Feet(s).X > run)) Assert.Fail($"the body ended on the face or the top: {Show(s)}");
    }

    // The control: the same walk off a 0.35 lip onto a level shelf is a step down within StepHeight, so the first tick
    // seats on the shelf, footed, and every later tick stays there.
    [Theory]
    [MemberData(nameof(Rates))]
    public void LipOntoLevelShelfSeatsInOneTick(string ground, int hz)
    {
        const float Lip = 0.35f;
        using Ground g = Make(ground, v => LipOntoFace(v, 0, Lip, 0, 0), (x, _) => x <= 0 ? 0 : -Lip,
            (_, _) => Vector3.UnitY);
        float dt = 1f / hz;
        MoveState s = Standing(new Vector3(g.IsTerrain ? 0 : FootRadius - 0.01f, 0, 0));
        for (int tick = 0; tick < hz; tick++)
        {
            s = g.Step(s, Vector2.UnitX, false, false, dt, Tuning);
            if (!(s.Grounded && s.SupportGranted)) Assert.Fail($"tick {tick} lost footing: {Show(s)}");
            if (!(Math.Abs(Feet(s).Y + Lip) <= HalfSkin)) Assert.Fail($"tick {tick} is not on the shelf: {Show(s)}");
        }
    }

    // A bank rises to +X from its toe at x 0 out of a floor at 0. A walker standing 0.2 short of the toe walks up it at
    // 6 m/s. A lander drops idle from 3 m above the bank 1.5 along it, without footing. Only a body that keeps its
    // footing reads the banded gate, MaxSlope + 3 degrees. So at 47 degrees the walker stays footed on every tick until
    // it passes x 1.5, while the lander is never footed on the bank and slides down it. At 49 degrees, past the band,
    // the walker is refused at the toe and never leaves the floor, and the lander slides. With both traction knobs at
    // zero the gate is bare, so 47 degrees refuses the walker as 49 does.
    [Theory]
    [MemberData(nameof(Rates))]
    public void BankHysteresis(string ground, int hz)
    {
        MoveTuning bare = Tuning with { TractionHysteresisRadians = 0, SlideFrictionRampRadians = 0 };
        foreach ((float degrees, MoveTuning tuning, bool walkerKeeps) in new[]
            { (47f, Tuning, true), (49f, Tuning, false), (47f, bare, false) })
        {
            float grade = MathF.Tan(Radians(degrees));
            Vector3 normal = RisingNormal(grade);
            using Ground g = Make(ground, v => RisingFace(v, degrees, 0, 4),
                (x, _) => x < 0 ? 0 : grade * x, (x, _) => x < 0 ? Vector3.UnitY : normal);
            Walker(g, hz, tuning, walkerKeeps, degrees);
            Lander(g, hz, tuning, grade, degrees);
        }
    }

    const float ProbeX = 1.5f;

    static string DescribeBank(float degrees, in MoveTuning tuning) =>
        $"{degrees} degrees, band {tuning.TractionHysteresisRadians}";

    static void Walker(Ground g, int hz, in MoveTuning tuning, bool keeps, float degrees)
    {
        float dt = 1f / hz;
        MoveState s = Standing(new Vector3(-0.2f, 0, 0));
        for (int tick = 0; tick < 4 * hz && Feet(s).X < ProbeX; tick++)
        {
            s = g.Step(s, Vector2.UnitX, false, false, dt, tuning);
            if (keeps)
            {
                if (!(s.Grounded && s.SupportGranted))
                    Assert.Fail($"{DescribeBank(degrees, tuning)}: walker tick {tick} lost footing: {Show(s)}");
            }
            else if (Footed(s) && !(Math.Abs(Feet(s).Y) <= HalfSkin && Feet(s).X <= HalfSkin))
                Assert.Fail($"{DescribeBank(degrees, tuning)}: walker tick {tick} footed on the bank: {Show(s)}");
        }
        if (keeps)
        {
            if (!(Feet(s).X >= ProbeX)) Assert.Fail($"{DescribeBank(degrees, tuning)}: the walker stalled: {Show(s)}");
        }
        else if (!(Feet(s).X <= HalfSkin && s.Grounded))
            Assert.Fail($"{DescribeBank(degrees, tuning)}: the walker was not held at the toe: {Show(s)}");
    }

    static void Lander(Ground g, int hz, in MoveTuning tuning, float grade, float degrees)
    {
        float dt = 1f / hz;
        var start = new Vector3(ProbeX, grade * ProbeX + 3, 0);
        MoveState s = Falling(start);
        for (int tick = 0; tick < 4 * hz; tick++)
        {
            s = g.Step(s, Vector2.Zero, false, false, dt, tuning);
            if (Footed(s) && !(Math.Abs(Feet(s).Y) <= HalfSkin && Feet(s).X <= HalfSkin))
                Assert.Fail($"{DescribeBank(degrees, tuning)}: lander tick {tick} footed on the bank: {Show(s)}");
        }
        if (!(Feet(s).Y < start.Y - 3 - 1)) Assert.Fail($"{DescribeBank(degrees, tuning)}: the lander never slid: {Show(s)}");
        if (!(Feet(s).X < ProbeX)) Assert.Fail($"{DescribeBank(degrees, tuning)}: the lander slid uphill: {Show(s)}");
    }

    // The 47 degree bank, inside the band. The walker keeps its footing up the bank and jumps once its feet pass x 0.5.
    // The jump ungrounds it, so the next tick reads the bare gate and the bank is steep, but the jump still rises
    // after the tick's gravity, so that tick flies instead of sliding: it is not footed, its vertical speed is
    // the closed form's first tick, JumpSpeed - g dt, and its feet rise at least the closed form's first-tick rise,
    // JumpSpeed dt - g dt^2, less half a skin.
    [Theory]
    [MemberData(nameof(Rates))]
    public void JumpFromABankInsideTheBandLeavesIt(string ground, int hz) => JumpFromTheBand(ground, hz, run: false);

    // The same bank and jump at run speed. Running uphill carries RunSpeed sin(47) into the bank's plane, more than
    // the jump's JumpSpeed - g dt carries out of it at either rate, so the jump's velocity still points into the bank.
    // The tick decides on its vertical speed after gravity, which a jump always has positive, so the run leaves the
    // bank on the same closed form.
    [Theory]
    [MemberData(nameof(Rates))]
    public void RunningJumpFromABankInsideTheBandLeavesIt(string ground, int hz) =>
        JumpFromTheBand(ground, hz, run: true);

    static void JumpFromTheBand(string ground, int hz, bool run)
    {
        const float LaunchX = 0.5f;
        float grade = MathF.Tan(Radians(47));
        Vector3 normal = RisingNormal(grade);
        using Ground g = Make(ground, v => RisingFace(v, 47, 0, 4), (x, _) => x < 0 ? 0 : grade * x,
            (x, _) => x < 0 ? Vector3.UnitY : normal);
        float dt = 1f / hz;
        MoveState s = Standing(new Vector3(-0.2f, 0, 0));
        for (int tick = 0; tick < 4 * hz && Feet(s).X < LaunchX; tick++)
        {
            s = g.Step(s, Vector2.UnitX, run, false, dt, Tuning);
            if (!s.Grounded) Assert.Fail($"tick {tick} lost footing on the bank: {Show(s)}");
        }
        if (!(Feet(s).X >= LaunchX)) Assert.Fail($"the walker never reached x {LaunchX}: {Show(s)}");
        if (!(Feet(s).Y >= grade * Feet(s).X - HalfSkin)) Assert.Fail($"the walker is not on the bank: {Show(s)}");
        s = g.Step(s, Vector2.UnitX, run, true, dt, Tuning);
        if (s.VerticalVelocity != Tuning.JumpSpeed) Assert.Fail($"the walker did not jump: {Show(s)}");
        float launch = Feet(s).Y;

        MoveState next = g.Step(s, Vector2.UnitX, run, false, dt, Tuning);
        if (Footed(next)) Assert.Fail($"the jump stayed on the bank: {Show(next)}");
        if (!(Math.Abs(next.VerticalVelocity - (Tuning.JumpSpeed - Tuning.Gravity * dt)) <= 1e-3))
            Assert.Fail($"the jump lost its speed: {Show(next)}");
        double rise = (double)Tuning.JumpSpeed * dt - (double)Tuning.Gravity * dt * dt;
        if (!(Feet(next).Y - launch >= rise - HalfSkin)) Assert.Fail($"the jump did not rise {rise}: {Show(next)}");
    }
}
