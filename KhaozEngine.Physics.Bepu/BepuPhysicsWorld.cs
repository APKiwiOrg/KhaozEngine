using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using KhaozEngine.Physics;

using BepuSim = BepuPhysics.Simulation;
using BepuStaticHandle = BepuPhysics.StaticHandle;
using BepuBodyHandle = BepuPhysics.BodyHandle;
using BepuConstraintHandle = BepuPhysics.ConstraintHandle;
using SeamHandle = KhaozEngine.Physics.StaticHandle;
using SeamConstraintHandle = KhaozEngine.Physics.ConstraintHandle;

namespace KhaozEngine.Physics.Bepu;

/// <summary>BepuPhysics v2 backend for <see cref="IPhysicsWorld"/>. Deterministic (null dispatcher, fixed
/// SolveDescription, per-step gravity applied uniformly). Mutations are exclusive, and reads may run on
/// several threads at once (see <see cref="IPhysicsConcurrentReadSource"/>). The only assembly in the
/// engine that references BepuPhysics; consumers depend on the dependency-free <c>KhaozEngine.Physics</c> seam
/// and add this backend explicitly, matching the Netcode.LiteNetLib / WorldStore.Sqlite pattern.</summary>
public sealed partial class BepuPhysicsWorld : IPhysicsWorld
{
    /// <summary>Standard Earth gravity (m/s^2, -Y) used when no gravity is supplied to the constructor.</summary>
    public static readonly Vector3 DefaultGravity = new(0f, -9.81f, 0f);

    /// <summary>Default solver substep count. Four gives dynamic-body contacts stable resolution and lets the
    /// stiff restitution reflection rebound within a step. This value is part of the deterministic fingerprint
    /// (see the constructor's <c>substepCount</c> parameter).</summary>
    public const int DefaultSubstepCount = 4;

    /// <summary>Default solver velocity-iteration count. Part of the deterministic fingerprint (see the
    /// constructor's <c>velocityIterationCount</c> parameter).</summary>
    public const int DefaultVelocityIterationCount = 8;

    // The simulation's allocator. Only writers use it. Reads allocate from their interval's QueryScratch.
    private readonly BufferPool _pool;
    private readonly BepuSim _sim;

    // Seam int id -> (Bepu StaticHandle, shape TypedIndex) mapping.
    // The TypedIndex is stored so we can remove the shape from _sim.Shapes on RemoveStatic;
    // Statics.Remove only removes the body entry, not the shape, so without this the shape
    // pool grows unbounded across streaming load/unload cycles.
    private readonly Dictionary<int, (BepuStaticHandle Handle, TypedIndex Shape)> _handles = new();
    private readonly Dictionary<int, BepuAuthoredFeatures> _authoredStatics = new();
    // Reverse of _handles: Bepu static handle value -> seam int id. Lets ResolveSeamHandle resolve a ray/sweep
    // hit in O(1) instead of scanning every entry in _handles (every static hit from Raycast/SweepCapsule calls
    // it). Kept in lockstep with _handles by the two AddStaticEntry/RemoveStaticEntry helpers below. Nothing
    // else may write to either dictionary. Bepu recycles freed handle values, so this MUST be cleared on
    // removal or a later static could be mis-resolved to a stale, already-removed seam id.
    private readonly Dictionary<int, int> _reverseHandles = new();
    // Seam int id -> (Bepu BodyHandle, shape TypedIndex) for dynamic bodies. Same shape-pool discipline:
    // Bodies.Remove frees the body entry but NOT the shape, so RecursivelyRemoveAndDispose on RemoveDynamic
    // keeps the shape pool from growing across body add/remove cycles.
    private readonly Dictionary<int, (BepuBodyHandle Handle, TypedIndex Shape)> _dynamics = new();
    private readonly Dictionary<int, int> _reverseDynamics = new();
    // Restitution bookkeeping for the explicit bounce pass in Step (see Step): the set of dynamic-body ids with a
    // non-zero restitution, each id's coefficient, and a scratch snapshot of pre-step velocities (reused to avoid
    // per-step allocation). A body with zero restitution is never in these, so the common case adds no overhead.
    private readonly HashSet<int> _restitutiveDynamics = new();
    private readonly Dictionary<int, float> _restitutionOf = new();
    private readonly Dictionary<int, Vector3> _preStepVel = new();
    private int _nextId;

    // Constraint bookkeeping. A seam constraint id -> the Bepu constraint handle(s) it created (a slider expands
    // to three), the dynamic-body ids it connects (for reverse cleanup), and any shapeless kinematic anchor bodies
    // this constraint owns (created for a world-space static anchor end and removed with the constraint). The
    // reverse index maps a dynamic-body id to the constraint ids that touch it, so RemoveDynamic cleans a body's
    // constraints before removing the body (Bepu would corrupt / assert if a removed body still had constraints).
    private readonly Dictionary<int, ConstraintEntry> _constraints = new();
    private readonly Dictionary<int, List<int>> _bodyConstraints = new();
    private int _nextConstraintId;

    private readonly struct ConstraintEntry
    {
        public readonly BepuConstraintHandle[] BepuHandles;   // 1..4 solver handles making up this joint (a slider is 3; a motor/servo adds a 4th)
        public readonly int BodyIdA;                          // -1 if end A is a world anchor (never true today, A is always dynamic)
        public readonly int BodyIdB;                          // -1 if end B is a world anchor
        public readonly BepuBodyHandle[] AnchorBodies;        // shapeless kinematic anchor bodies this constraint owns (0..1)
        public readonly ConstraintFactory.MotorState Motor;   // re-description state for a powered drive (Kind None if the joint is passive)

        public ConstraintEntry(BepuConstraintHandle[] bepuHandles, int bodyIdA, int bodyIdB, BepuBodyHandle[] anchorBodies, ConstraintFactory.MotorState motor)
        {
            BepuHandles = bepuHandles;
            BodyIdA = bodyIdA;
            BodyIdB = bodyIdB;
            AnchorBodies = anchorBodies;
            Motor = motor;
        }
    }

    /// <summary>A world with standard Earth gravity (<see cref="DefaultGravity"/>).</summary>
    public BepuPhysicsWorld() : this(DefaultGravity) { }

    /// <summary>A world with the given <paramref name="gravity"/> (m/s^2) and, optionally, an explicit solver
    /// configuration. Pass <c>Vector3.Zero</c> for gravity to get the static-only, non-falling behaviour of the
    /// pre-dynamics backend.</summary>
    /// <param name="gravity">Uniform gravity applied to every dynamic body each substep (m/s^2).</param>
    /// <param name="substepCount">Solver substep count (default <see cref="DefaultSubstepCount"/> = 4). This is
    /// PART OF THE DETERMINISM FINGERPRINT: changing it shifts the bit-exact result of any world containing
    /// dynamic bodies. A consumer with a determinism tripwire that was fingerprinted on the pre-dynamics backend
    /// (which used a single substep) can pin the old integrator by passing <c>substepCount: 1</c>. Changing this
    /// value is a legitimate fingerprint change, not a bug. Static-only queries (raycast/sweep/penetration) are
    /// unaffected by the substep count.</param>
    /// <param name="velocityIterationCount">Solver velocity-iteration count (default
    /// <see cref="DefaultVelocityIterationCount"/> = 8). Also part of the determinism fingerprint for dynamic
    /// worlds; pin it alongside <paramref name="substepCount"/> if you need a stable fingerprint.</param>
    public BepuPhysicsWorld(Vector3 gravity, int substepCount = DefaultSubstepCount, int velocityIterationCount = DefaultVelocityIterationCount)
    {
        _pool = new BufferPool();
        _sim = BepuSim.Create(
            _pool,
            new PhysicsNarrowPhaseCallbacks(new SpringSettings(30, 1)),
            new PhysicsPoseIntegratorCallbacks(gravity),
            // Substepping (default 4) gives dynamic-body contacts stable, deterministic resolution and lets the
            // stiff restitution reflection rebound within a step. Static-only queries (raycast/sweep/penetration)
            // are unaffected by the substep count. Both counts are exposed so a consumer with a determinism
            // tripwire can pin the integrator (they set the fingerprint for any dynamic-body world).
            new SolveDescription(velocityIterationCount: velocityIterationCount, substepCount: substepCount));
        _sweepEvidence = new CapsuleSweepEvidence(this);
    }

    public SeamHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null)
    {
        using QueryOperation scope = EnterStaticMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        BepuAuthoredFeatures? authored = shape switch
        {
            ConvexHullShape or CompoundShape => new(),
            TriangleMeshShape mesh when mesh.Indices.Length % 3 == 0 &&
                mesh.Indices.Length / 3 <= CapsuleFeatureMesh.MaximumTriangles => BepuAuthoredFeatures.SourceOrderedMesh,
            _ => null,
        };
        var shapeIndex = ShapeFactory.Add(_sim, _pool, shape, authored);
        var desc = new StaticDescription(pose.Position, pose.Orientation, shapeIndex);
        var bepuHandle = _sim.Statics.Add(desc);

        int id = _nextId++;
        AddStaticEntry(id, bepuHandle, shapeIndex);
        if (authored is { IsEmpty: false }) _authoredStatics.Add(id, authored);
        CompleteSweepMutation(evidence, changedStatic: id);
        return new SeamHandle(id);
    }

    public void RemoveStatic(SeamHandle handle)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        if (_handles.TryGetValue(handle.Value, out var entry))
        {
            StaticGeometryChanged();
            _sim.Statics.Remove(entry.Handle);
            // Remove the shape from the shape pool. Compound shapes need recursive removal
            // to free child shapes; simple convex shapes (Box, Sphere, Capsule, etc.) use Remove.
            // RecursivelyRemoveAndDispose handles both cases safely.
            _sim.Shapes.RecursivelyRemoveAndDispose(entry.Shape, _pool);
            RemoveStaticEntry(handle.Value, entry.Handle);
        }
        CompleteSweepMutation(evidence);
    }

    // Single point of truth for adding to _handles/_reverseHandles together. See the field comment on
    // _reverseHandles for why both must move in lockstep.
    private void AddStaticEntry(int id, BepuStaticHandle handle, TypedIndex shape)
    {
        _handles[id] = (handle, shape);
        _reverseHandles[handle.Value] = id;
        CaptureStaticSweepGeometry(id, shape);
    }

    // Single point of truth for removing from _handles/_reverseHandles together.
    private void RemoveStaticEntry(int id, BepuStaticHandle handle)
    {
        _handles.Remove(id);
        _authoredStatics.Remove(id);
        _reverseHandles.Remove(handle.Value);
        _sweepStaticBounds.Remove(id);
        _unprovedSweepStatics.Remove(id);
        RemoveSweepGeometry(id, dynamic: false);
    }

    public DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body, PhysicsMaterial? material = null)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        var rigidPose = new RigidPose(pose.Position, pose.Orientation);
        var velocity = new BodyVelocity(body.LinearVelocity, body.AngularVelocity);
        // Sleep threshold: negative keeps the Bepu default; otherwise honour the caller (0 disables sleep).
        float sleep = body.SleepThreshold < 0f ? 0.01f : body.SleepThreshold;
        var activity = new BodyActivityDescription(sleep);

        int id = _nextId++;
        BepuBodyHandle bepuHandle;
        TypedIndex shapeIndex;

        if (body.Mass <= 0f)
        {
            // Infinite-mass (kinematic) body: no inertia, unaffected by gravity/impacts but still moved by its
            // velocity. Reuse the static/kinematic shape path (base-alignment wrappers, no inertia needed).
            // Force kinematics to NEVER sleep (negative sleep threshold): a kinematic body's velocity is applied
            // by the pose integrator only while it is awake, so a body coasting on a constant velocity through
            // empty space (no contacts to keep its island awake) would otherwise fall asleep mid-flight and
            // silently stop moving. This is a one-line activity override with no other behaviour change - a
            // kinematic body has no dynamics to settle, so there is nothing legitimate for it to sleep for.
            shapeIndex = ShapeFactory.Add(_sim, _pool, shape);
            var kinematicActivity = new BodyActivityDescription(-1f);
            var desc = BodyDescription.CreateKinematic(rigidPose, velocity, new CollidableDescription(shapeIndex), kinematicActivity);
            bepuHandle = _sim.Bodies.Add(desc);
        }
        else
        {
            shapeIndex = ShapeFactory.AddDynamic(_sim, _pool, shape, body.Mass, out BodyInertia inertia);
            var desc = BodyDescription.CreateDynamic(rigidPose, velocity, inertia, new CollidableDescription(shapeIndex), activity);
            bepuHandle = _sim.Bodies.Add(desc);
        }

        _dynamics[id] = (bepuHandle, shapeIndex);
        _reverseDynamics[bepuHandle.Value] = id;
        CaptureDynamicSweepGeometry(id, shapeIndex);
        float restitution = material?.Restitution ?? 0f;
        if (restitution > 0f)
        {
            _restitutiveDynamics.Add(id);
            _restitutionOf[id] = restitution;
        }
        CompleteSweepMutation(evidence);
        return new DynamicBodyHandle(id);
    }

    public void RemoveDynamic(DynamicBodyHandle handle)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        if (_dynamics.TryGetValue(handle.Value, out var entry))
        {
            // Remove every constraint touching this body FIRST. Bepu corrupts / asserts if a body is removed while
            // it still has solver constraints, so a constrained body's joints must be torn down before the body.
            // Copy the id list before iterating: RemoveConstraintInternal mutates _bodyConstraints.
            if (_bodyConstraints.TryGetValue(handle.Value, out var constraintIds))
            {
                foreach (int cid in constraintIds.ToArray())
                    RemoveConstraintInternal(cid);
                _bodyConstraints.Remove(handle.Value);
            }

            _sim.Bodies.Remove(entry.Handle);
            _sim.Shapes.RecursivelyRemoveAndDispose(entry.Shape, _pool);
            _dynamics.Remove(handle.Value);
            _reverseDynamics.Remove(entry.Handle.Value);
            _sweepDynamicBounds.Remove(handle.Value);
            _unprovedSweepDynamics.Remove(handle.Value);
            RemoveSweepGeometry(handle.Value, dynamic: true);
            _restitutiveDynamics.Remove(handle.Value);
            _restitutionOf.Remove(handle.Value);
        }
        CompleteSweepMutation(evidence);
    }

    public SeamConstraintHandle AddConstraint(in ConstraintDescription description)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        // Resolve each end to a Bepu body handle + current pose. A dynamic end resolves to its live body (stale
        // -> ArgumentException, matching the seam pattern); a world-space anchor end pins a fresh infinite-mass
        // SHAPELESS kinematic body at the anchor pose (Bepu has no one-body position joint, so the static side
        // must be a body; shapeless keeps it out of the broadphase so it is invisible to queries). At least one
        // end must be dynamic - a joint between two world anchors could never move.
        if (description.A.IsWorldAnchor && description.B.IsWorldAnchor)
            throw new ArgumentException("A constraint needs at least one dynamic body end; both ends are world anchors.", nameof(description));

        var anchorBodies = new List<BepuBodyHandle>(1);
        (BepuBodyHandle handleA, RigidPose poseA, int bodyIdA) = ResolveEnd(description.A, anchorBodies);
        (BepuBodyHandle handleB, RigidPose poseB, int bodyIdB) = ResolveEnd(description.B, anchorBodies);

        var resolved = new ConstraintFactory.Resolved(handleA, handleB, poseA, poseB);
        // Up to 4 Bepu handles: a slider expands to 3 and a powered drive (motor/servo) adds a 4th.
        Span<BepuConstraintHandle> buffer = stackalloc BepuConstraintHandle[4];
        int count = ConstraintFactory.Build(_sim, description, resolved, buffer, out ConstraintFactory.MotorState motor);
        var bepuHandles = new BepuConstraintHandle[count];
        for (int i = 0; i < count; i++) bepuHandles[i] = buffer[i];

        int id = _nextConstraintId++;
        _constraints[id] = new ConstraintEntry(bepuHandles, bodyIdA, bodyIdB, anchorBodies.ToArray(), motor);
        if (bodyIdA >= 0) AddBodyConstraintLink(bodyIdA, id);
        if (bodyIdB >= 0) AddBodyConstraintLink(bodyIdB, id);
        CompleteSweepMutation(evidence);
        return new SeamConstraintHandle(id);
    }

    public void RemoveConstraint(SeamConstraintHandle handle)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        RemoveConstraintInternal(handle.Value);
        CompleteSweepMutation(evidence);
    }

    public void SetConstraintTarget(SeamConstraintHandle handle, float target)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        // Stale handle (body removed, or constraint removed) throws, matching the mutation throw-on-stale pattern
        // (GetDynamicPose / SetDynamicVelocity do the same on a dead body).
        if (!_constraints.TryGetValue(handle.Value, out var entry))
            throw new ArgumentException($"ConstraintHandle {handle.Value} is not a live constraint.", nameof(handle));
        if (entry.Motor.Kind == ConstraintMotor.None)
            throw new ArgumentException($"Constraint {handle.Value} has no motor or servo to retarget.", nameof(handle));
        // Re-describe the live motor/servo Bepu constraint with the new target: allocation-free, wakes the bodies.
        ConstraintFactory.ApplyTarget(_sim, entry.Motor, target);
        CompleteSweepMutation(evidence);
    }

    // Resolves a seam attachment to a Bepu body: a dynamic end to its live body (throws if stale), a world anchor
    // to a NEW kinematic body created here and recorded in `anchorBodies` (owned by this constraint, removed with
    // it). Returns the Bepu handle, the body's current pose, and the seam dynamic-body id (-1 for an anchor).
    private (BepuBodyHandle Handle, RigidPose Pose, int BodyId) ResolveEnd(ConstraintAttachment end, List<BepuBodyHandle> anchorBodies)
    {
        if (end.Body is DynamicBodyHandle dyn)
        {
            BepuBodyHandle h = RequireDynamic(dyn);
            RigidPose pose = _sim.Bodies.GetBodyReference(h).Pose;
            return (h, pose, dyn.Value);
        }

        // World anchor: an infinite-mass, SHAPELESS kinematic body at the anchor pose. Passing a default
        // CollidableDescription (a default TypedIndex, .Exists == false) means the body carries no collidable,
        // so it never enters the broadphase: it is a pure solver mass point, invisible to every raycast and
        // sweep by construction, regardless of the query's QueryMobility. A shape-bearing kinematic anchor
        // would be hit by QueryMobility.All/Dynamics queries (kinematic counts as non-static), which snags a
        // character's collide-and-slide sweep on the invisible pivot of a world-anchored hinge/rope. It never
        // sleeps (kinematic) but with zero velocity it stays put, giving a fixed solve target. Empirically
        // verified against Bepu 2.4: a shapeless kinematic body is missed by ray/sweep yet still anchors a
        // BallSocket that holds a dynamic body. No shape is created, so there is no shape to dispose on removal.
        var rigidPose = new RigidPose(end.WorldAnchor.Position, end.WorldAnchor.Orientation);
        var desc = BodyDescription.CreateKinematic(rigidPose, default(CollidableDescription), new BodyActivityDescription(-1f));
        BepuBodyHandle anchor = _sim.Bodies.Add(desc);
        anchorBodies.Add(anchor);
        return (anchor, rigidPose, -1);
    }

    private void AddBodyConstraintLink(int bodyId, int constraintId)
    {
        if (!_bodyConstraints.TryGetValue(bodyId, out var list))
        {
            list = new List<int>(1);
            _bodyConstraints[bodyId] = list;
        }
        list.Add(constraintId);
    }

    private void RemoveConstraintInternal(int constraintId)
    {
        if (!_constraints.TryGetValue(constraintId, out var entry))
            return; // double-remove, or a constraint already torn down by body removal: safe no-op.

        // Remove the solver constraint(s). ConstraintExists guards against a handle Bepu already reclaimed (it
        // cannot happen through the seam, but the check keeps removal crash-proof under any ordering).
        foreach (var bepuHandle in entry.BepuHandles)
        {
            if (_sim.Solver.ConstraintExists(bepuHandle))
                _sim.Solver.Remove(bepuHandle);
        }

        // Drop the reverse links from each connected dynamic body.
        UnlinkBodyConstraint(entry.BodyIdA, constraintId);
        UnlinkBodyConstraint(entry.BodyIdB, constraintId);

        // Remove any kinematic anchor bodies this constraint owned. The anchors are shapeless (created with a
        // default collidable in ResolveEnd), so there is no shape to dispose - just remove the body.
        foreach (var anchor in entry.AnchorBodies)
        {
            if (_sim.Bodies.BodyExists(anchor))
                _sim.Bodies.Remove(anchor);
        }

        _constraints.Remove(constraintId);
    }

    private void UnlinkBodyConstraint(int bodyId, int constraintId)
    {
        if (bodyId < 0) return;
        if (_bodyConstraints.TryGetValue(bodyId, out var list))
        {
            list.Remove(constraintId);
            if (list.Count == 0) _bodyConstraints.Remove(bodyId);
        }
    }

    public Pose GetDynamicPose(DynamicBodyHandle handle)
    {
        using QueryOperation scope = EnterQuery();
        var body = _sim.Bodies.GetBodyReference(RequireDynamic(handle));
        RigidPose p = body.Pose;
        return new Pose(p.Position, p.Orientation);
    }

    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular)
    {
        using QueryOperation scope = EnterQuery();
        var body = _sim.Bodies.GetBodyReference(RequireDynamic(handle));
        BodyVelocity v = body.Velocity;
        linear = v.Linear;
        angular = v.Angular;
    }

    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        var body = _sim.Bodies.GetBodyReference(RequireDynamic(handle));
        body.Velocity = new BodyVelocity(linear, angular);
        body.Awake = true; // a velocity change must wake a sleeping body or it will not move
        CompleteSweepMutation(evidence);
    }

    public bool IsAwake(DynamicBodyHandle handle)
    {
        using QueryOperation scope = EnterQuery();
        return _sim.Bodies.GetBodyReference(RequireDynamic(handle)).Awake;
    }

    private BepuBodyHandle RequireDynamic(DynamicBodyHandle handle)
    {
        if (!_dynamics.TryGetValue(handle.Value, out var entry))
            throw new ArgumentException($"DynamicBodyHandle {handle.Value} is not a live dynamic body.", nameof(handle));
        return entry.Handle;
    }

    public void Step(float dt)
    {
        using QueryOperation scope = EnterMutation();
        CapsuleSweepEvidence.Mutation evidence = BeginSweepMutation();
        // Explicit, deterministic, approximate restitution (a game-feel bounce, NOT a true coefficient of
        // restitution). Bepu 2.4 has no restitution coefficient and its contact MaximumRecoveryVelocity only acts
        // on penetration depth (which gives a constant-height limit cycle, not a decaying bounce). So for every
        // awake restitutive dynamic body we snapshot the velocity, let the solver arrest the impact this step, and
        // if the body's speed along the pre-step motion direction was reduced by a contact (the solver removed
        // approach velocity), we return restitution x the removed speed along that direction. The bounce decays
        // geometrically with restitution and stays fully deterministic under fixed dt, but it is a BOUNDED
        // post-solve reflection: it can over-restitute by up to the contact recovery velocity, and the apex is not
        // analytically pinned (a hard impact spreads its arrest over 2-3 substeps). Non-restitutive bodies are
        // untouched.
        if (_restitutiveDynamics.Count > 0)
        {
            _preStepVel.Clear();
            foreach (int id in _restitutiveDynamics)
            {
                var body = _sim.Bodies.GetBodyReference(_dynamics[id].Handle);
                if (body.Awake)
                    _preStepVel[id] = body.Velocity.Linear;
            }

            _sim.Timestep(dt, null);

            foreach (var kv in _preStepVel)
            {
                Vector3 pre = kv.Value;
                float preSpeed = pre.Length();
                if (preSpeed < 1e-4f) continue;
                var body = _sim.Bodies.GetBodyReference(_dynamics[kv.Key].Handle);
                if (!body.Exists) continue;
                Vector3 dir = pre / preSpeed;                       // pre-step motion direction (unit)
                Vector3 post = body.Velocity.Linear;
                // Speed along the pre-step direction that a contact removed this step (>0 means arrested).
                float removed = preSpeed - Vector3.Dot(post, dir);
                if (removed <= 0.05f) continue;                     // ignore ordinary damping/friction, only real impacts
                float restitution = _restitutionOf[kv.Key];
                // Reflect: add restitution x the removed approach speed back, but in the OPPOSITE direction, so the
                // body rebounds at restitution x its arrested approach speed.
                body.Velocity.Linear = post - dir * (restitution * removed);
                body.Awake = true;
            }
        }
        else
        {
            _sim.Timestep(dt, null);
        }
        CompleteSweepMutation(evidence);
    }

    public void Dispose()
    {
        using QueryOperation scope = EnterMutation(allowDisposed: true);
        BeginSweepMutation();
        if (_disposed) return;
        _disposed = true;
        StaticGeometryChanged();
        try
        {
            ClearSweepGeometry();
            _authoredStatics.Clear();
            _sim.Dispose();
            _pool.Clear();
        }
        // Disposal is exclusive, so every reader interval has already returned its scratch.
        finally { _queryGate.ScratchPool.Close(); }
    }
}

// Pose integrator that applies a uniform gravity to every dynamic body each substep. Deterministic: the
// gravity vector is fixed at construction and the per-step gravity*dt delta is computed once in
// PrepareForIntegration (no per-body branching, no wall clock, no randomness). Kinematic bodies are not
// velocity-integrated (IntegrateVelocityForKinematics = false), so infinite-mass bodies ignore gravity.
internal struct PhysicsPoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    private readonly Vector3 _gravity;
    private Vector3Wide _gravityDt;

    public PhysicsPoseIntegratorCallbacks(Vector3 gravity)
    {
        _gravity = gravity;
        _gravityDt = default;
    }

    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
    public readonly bool AllowSubstepsForUnconstrainedBodies => false;
    public readonly bool IntegrateVelocityForKinematics => false;

    public void Initialize(BepuSim simulation) { }

    public void PrepareForIntegration(float dt)
    {
        // Precompute gravity * dt once per (sub)step and broadcast to the SIMD-wide form used per bundle.
        Vector3Wide.Broadcast(_gravity * dt, out _gravityDt);
    }

    public void IntegrateVelocity(
        Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation,
        BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex,
        Vector<float> dt, ref BodyVelocityWide velocity)
    {
        Vector3Wide.Add(velocity.Linear, _gravityDt, out velocity.Linear);
    }
}

// Narrow-phase callbacks. Contacts are inelastic here (no restitution in the solver): restitution is applied
// deterministically by BepuPhysicsWorld.Step as an explicit post-solve velocity reflection (Bepu 2.4 has no
// restitution coefficient and its contact recovery velocity only acts on penetration, giving a constant-height
// limit cycle rather than a real coefficient of restitution). Contacts are only generated when at least one
// body is dynamic (a purely static pair never collides).
internal struct PhysicsNarrowPhaseCallbacks : INarrowPhaseCallbacks
{
    public SpringSettings ContactSpringiness;
    public float MaximumRecoveryVelocity;
    public float FrictionCoefficient;

    public PhysicsNarrowPhaseCallbacks(SpringSettings springSettings, float maxRecoveryVelocity = 2f, float frictionCoefficient = 1f)
    {
        ContactSpringiness = springSettings;
        MaximumRecoveryVelocity = maxRecoveryVelocity;
        FrictionCoefficient = frictionCoefficient;
    }

    public void Initialize(BepuSim simulation)
    {
        if (ContactSpringiness.AngularFrequency == 0 && ContactSpringiness.TwiceDampingRatio == 0)
        {
            ContactSpringiness = new SpringSettings(30, 1);
            MaximumRecoveryVelocity = 2f;
            FrictionCoefficient = 1f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
        => a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial.FrictionCoefficient = FrictionCoefficient;
        pairMaterial.MaximumRecoveryVelocity = MaximumRecoveryVelocity;
        pairMaterial.SpringSettings = ContactSpringiness;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold)
        => true;

    public void Dispose() { }
}
