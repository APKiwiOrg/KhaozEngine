using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

// Bounds come from the geometry, closed forms or spec invariants, never from a run, and none is finer than half the
// contact skin. A prop face of 60 degrees or steeper meets the shell before the footprint, so a prop falls along it.
internal static class ContactScenario
{
    internal static readonly MoveTuning Tuning = MoveTuning.Default;
    internal const float HalfSkin = ShellMotion.ContactSkin / 2;
    internal static float HalfHeight => Tuning.CapsuleHalfHeight;
    // The default settings' foot disc: half the capsule radius.
    internal static float FootRadius => 0.5f * Tuning.CapsuleRadius;

    internal static float Abyss(float x, float z) => -1000;

    /// <summary>What the body moves on: installed statics over a terrain far below, or analytic terrain.</summary>
    internal sealed class Ground(FootSupportScene? scene, Func<float, float, float> height,
        Func<float, float, Vector3>? normal = null) : IDisposable
    {
        internal bool IsTerrain => scene is null;

        // Every scenario tick holds the terrain floor: no tick ends with its feet more than half a skin below the
        // analytic terrain at its axis. Its ground signals are finite, and a continuous climb never also reports
        // an isolated step.
        internal MoveState Step(in MoveState state, Vector2 moveDir, bool run, bool jump, float dt,
            in MoveTuning tuning)
        {
            MoveState next = ContactController.Step(state, moveDir, moveDir == Vector2.Zero ? 0 : 1, run, jump, dt,
                height, tuning, normal, scene?.Physics, null, null);
            Vector3 feet = next.Position - tuning.CapsuleHalfHeight * Vector3.UnitY;
            float floor = height(feet.X, feet.Z);
            if (!(feet.Y >= floor - HalfSkin))
                Assert.Fail($"the feet ended below the terrain at {floor}: {Show(next)}");
            if (!(float.IsFinite(next.ClimbRate) && float.IsFinite(next.ClimbRateEwma) && float.IsFinite(next.StepDeltaY)))
                Assert.Fail($"a ground signal is not finite: {Show(next)}");
            if (next.ClimbRate != 0f && next.StepDeltaY != 0f)
                Assert.Fail($"a climb rate and a step event on one tick: {next.ClimbRate}, {next.StepDeltaY}");
            return next;
        }

        public void Dispose() => scene?.Dispose();
    }

    internal static Ground Make(string ground, Func<SceneVariant, FootSupportScene> scene, Func<float, float, float> terrain,
        Func<float, float, Vector3> normal) => ground switch
        {
            "box" => new Ground(scene(SceneVariant.Box), Abyss),
            "mesh" => new Ground(scene(SceneVariant.Mesh), Abyss),
            _ => new Ground(null, terrain, normal),
        };

    internal static MoveState Standing(Vector3 feet) => new() { Position = feet + HalfHeight * Vector3.UnitY, Grounded = true };

    internal static MoveState Falling(Vector3 feet) =>
        new() { Position = feet + HalfHeight * Vector3.UnitY, TimeSinceGrounded = 1 };

    internal static Vector3 Feet(in MoveState state) => state.Position - HalfHeight * Vector3.UnitY;

    internal static bool Footed(in MoveState s) => s.Grounded || s.SupportGranted;

    internal static string Show(in MoveState s) =>
        $"feet {Feet(s)} vy {s.VerticalVelocity} grounded {s.Grounded} granted {s.SupportGranted} " +
        $"h {s.HorizontalVelocity}";

    // A plane through the origin rising to +X at this grade, and its honest normal.
    internal static Vector3 RisingNormal(float grade) => Vector3.Normalize(new Vector3(-grade, 1, 0));
}
