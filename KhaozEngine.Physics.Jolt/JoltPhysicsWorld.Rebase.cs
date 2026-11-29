using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private Vector3 _origin;

    public bool CanRebase => true;

    public Vector3 Origin
    {
        get
        {
            using var read = _gate.EnterRead();
            RequireLive();
            return _origin;
        }
    }

    public void Rebase(Vector3 newOrigin)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        Vector3 delta = _origin - newOrigin;
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(newOrigin), "The target frame must give a finite translation.");
        if (delta == Vector3.Zero)
            return;

        long generation = checked(_geometryGeneration + 1);
        long staticGeneration = checked(_staticGeneration + 1);
        TickEvidence staged = TranslateEvidence(_evidence, delta, (ulong)generation);
        int status = KhaozNative.khaoz_physics_rebase(_native.Token, PhysicsBatch.Vector(newOrigin));
        GC.KeepAlive(_native);
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status);
        }

        _evidence = staged;
        _geometryGeneration = generation;
        _staticGeneration = staticGeneration;
        _origin = newOrigin;
    }

    private static TickEvidence TranslateEvidence(TickEvidence source, Vector3 delta, ulong generation)
    {
        var bodies = (khaoz_body_record[])source.Bodies.Clone();
        var contacts = (khaoz_contact_record[])source.Contacts.Clone();
        var leaves = (khaoz_leaf_bounds[])source.Leaves.Clone();
        foreach (ref khaoz_body_record row in bodies.AsSpan())
            row.pose.position = Translate(row.pose.position, delta);
        foreach (ref khaoz_contact_record row in contacts.AsSpan())
        {
            row.witness_a = Translate(row.witness_a, delta);
            row.witness_b = Translate(row.witness_b, delta);
        }
        foreach (ref khaoz_leaf_bounds row in leaves.AsSpan())
        {
            row.pose.position = Translate(row.pose.position, delta);
            var min = Vector(row.minimum) + delta;
            var max = Vector(row.maximum) + delta;
            row.minimum = new khaoz_vec3
            {
                x = FloatUlp.Down(min.X),
                y = FloatUlp.Down(min.Y),
                z = FloatUlp.Down(min.Z),
            };
            row.maximum = new khaoz_vec3
            {
                x = FloatUlp.Up(max.X),
                y = FloatUlp.Up(max.Y),
                z = FloatUlp.Up(max.Z),
            };
            row.generation = generation;
        }
        return new TickEvidence(source.Tick, bodies, contacts, leaves);
    }

    private static khaoz_vec3 Translate(khaoz_vec3 point, Vector3 delta)
        => PhysicsBatch.Vector(Vector(point) + delta);
}
