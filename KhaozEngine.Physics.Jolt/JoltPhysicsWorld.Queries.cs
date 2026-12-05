using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter = default)
        => RaycastCore(origin, direction, maxDistance, out hit, filter, view: null);

    internal bool RaycastCore(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter,
        JoltQueryView? view)
    {
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_RAY,
            pose = PhysicsBatch.Pose(Pose.At(origin)),
            direction = PhysicsBatch.Vector(direction),
            max_distance = maxDistance,
        };
        khaoz_query_result result = Query(request, filter, view);
        hit = result.fields == 0 ? default : new RayHit(result.distance, Vector(result.witness), Vector(result.normal),
            StaticIdentity(result));
        return result.fields != 0;
    }

    public bool SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance, out SweepHit hit,
        QueryFilter filter = default)
        => SweepCapsuleCore(capsule, pose, direction, maxDistance, out hit, filter, view: null);

    internal bool SweepCapsuleCore(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance,
        out SweepHit hit, QueryFilter filter, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        ArgumentNullException.ThrowIfNull(capsule);
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_CAPSULE_SWEEP,
            flags = filter.CullBackFaces ? (uint)khaoz_query_flags.KHAOZ_QUERY_CULL_BACK_FACES : 0,
            pose = PhysicsBatch.Pose(pose),
            direction = PhysicsBatch.Vector(direction),
            max_distance = maxDistance,
            radius = capsule.Radius,
            length = capsule.Length,
        };
        khaoz_query_result result = QueryUnderRead(request, filter, view);
        hit = result.fields == 0 ? default : new SweepHit(result.distance, Vector(result.witness), Vector(result.normal),
            StaticIdentity(result));
        return result.fields != 0;
    }

    public bool ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv)
        => ComputePenetrationCore(capsule, pose, out mtv, view: null);

    internal bool ComputePenetrationCore(CapsuleShape capsule, Pose pose, out Vector3 mtv, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        ArgumentNullException.ThrowIfNull(capsule);
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_CAPSULE_PENETRATION,
            pose = PhysicsBatch.Pose(pose),
            radius = capsule.Radius,
            length = capsule.Length,
        };
        khaoz_query_result result = QueryUnderRead(request, QueryFilter.StaticsOnly, view);
        mtv = result.fields == 0 ? default : Vector(result.normal) * result.distance;
        return result.fields != 0;
    }

    public IPhysicsWorldQueryView CreateQueryViewExcludingStatics(ReadOnlySpan<StaticHandle> excludedStatics)
    {
        using var read = EnterQuery();
        var ids = new ulong[excludedStatics.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            int id = excludedStatics[i].Value;
            if (!_statics.ContainsKey(id))
                throw new ArgumentException($"StaticHandle {id} is not a live static.", nameof(excludedStatics));
            ids[i] = (ulong)id;
        }
        Array.Sort(ids);
        return new JoltQueryView(this, ids);
    }

    internal JoltWorldGate.Interval EnterQuery(JoltQueryView? view = null)
    {
        var interval = _gate.EnterRead();
        try
        {
            RequireLive();
            if (view is not null && !ReferenceEquals(view.SourceWorld, this))
                throw new ArgumentException("The view was not issued by this physics owner.", nameof(view));
            view?.ThrowIfDisposed();
            return interval;
        }
        catch
        {
            interval.Dispose();
            throw;
        }
    }

    internal void DisposeView(JoltQueryView view)
    {
        using var write = _gate.EnterWrite();
        view.MarkDisposed();
    }

    internal khaoz_query_result ReadFixtureQuery(khaoz_query request) => Query(request, default, view: null);

    private khaoz_query_result Query(khaoz_query request, QueryFilter filter, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        return QueryUnderRead(request, filter, view);
    }

    private unsafe khaoz_query_result QueryUnderRead(khaoz_query request, QueryFilter filter, JoltQueryView? view)
    {
        ReadOnlySpan<ulong> excluded = view == null ? [] : view.ExcludedIds;
        fixed (ulong* ids = excluded)
        {
            var selection = new khaoz_selection
            {
                excluded_ids = ids,
                excluded_count = (uint)excluded.Length,
                expected_generation = (ulong)_geometryGeneration,
                layer_mask = filter.Layers,
                mobility_mask = filter.Mobility switch
                {
                    QueryMobility.All => 0,
                    QueryMobility.Statics => (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC,
                    QueryMobility.Dynamics => (uint)(khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC | khaoz_mobility.KHAOZ_MOBILITY_DYNAMIC),
                    _ => throw new ArgumentOutOfRangeException(nameof(filter)),
                },
            };
            khaoz_query_result result = default;
            khaoz_counts counts = default;
            int status = KhaozNative.khaoz_physics_query(_native.Token, &selection, &request, 1, &result, 1, &counts);
            GC.KeepAlive(_native);
            PhysicsBatch.Check(status);
            RequireCopyCounts(1, counts);
            return result;
        }
    }

    private static StaticHandle? StaticIdentity(khaoz_query_result result) =>
        result.mobility == (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC ? new StaticHandle(checked((int)result.logical_id)) : null;

    internal static Vector3 Vector(khaoz_vec3 value) => new(value.x, value.y, value.z);

}
