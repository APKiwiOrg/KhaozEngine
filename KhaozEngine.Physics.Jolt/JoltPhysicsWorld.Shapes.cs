using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    private const uint DefaultQueryLayer = 1;
    private readonly Dictionary<int, khaoz_installed_shape> _statics = [];
    internal Dictionary<int, khaoz_installed_shape> InstalledStatics => _statics;
    private int _nextBodyId = 1;

    public StaticHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        ArgumentNullException.ThrowIfNull(shape);

        int id = _nextBodyId;
        int next = checked(id + 1);
        long generation = checked(_geometryGeneration + 1);
        long revision = checked(_staticGeneration + 1);
        _statics.EnsureCapacity(_statics.Count + 1);
        PhysicsMaterial surface = material ?? PhysicsMaterial.Default;
        var install = new khaoz_body_install
        {
            logical_id = (ulong)id,
            pose = PhysicsBatch.Pose(pose),
            mobility = (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC,
            layer_mask = DefaultQueryLayer,
            friction = surface.Friction,
            restitution = surface.Restitution,
        };

        khaoz_installed_shape installed = InstallShape(shape, install);
        _statics.Add(id, installed);
        _nextBodyId = next;
        _geometryGeneration = generation;
        _staticGeneration = revision;
        return new StaticHandle(id);
    }

    public void RemoveStatic(StaticHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_statics.TryGetValue(handle.Value, out khaoz_installed_shape installed))
            return;

        long generation = checked(_geometryGeneration + 1);
        long revision = checked(_staticGeneration + 1);
        Apply(khaoz_operation_tag.KHAOZ_OP_REMOVE_STATIC, new khaoz_remove_static
        {
            logical_id = (ulong)handle.Value,
            body = new khaoz_reference { token = installed.body },
        });
        _statics.Remove(handle.Value);
        _proofEvidence.Retire(installed.shape);
        _geometryGeneration = generation;
        _staticGeneration = revision;
    }

    private unsafe khaoz_installed_shape InstallShape(PhysicsShape shape, khaoz_body_install install)
        => InstallShape(shape, install, null);

    private unsafe khaoz_installed_shape InstallShape(PhysicsShape shape, khaoz_body_install install,
        khaoz_rigid_motion* motion)
    {
        var inputs = new JoltShapeInput(shape);
        khaoz_installed_shape result = default;
        khaoz_operation_error error = default;
        int status = inputs.Install(_native, &install, &result, &error, motion);
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status, error);
        }
        _proofEvidence.RegisterSource(result.shape, inputs.Authored);
        return result;
    }

    internal khaoz_geometry_leaf[] CopyShapeLeaves(ulong shape)
        => CopyShapeGeometry<khaoz_geometry_leaf>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_LEAF);

    internal khaoz_geometry_manifest[] CopyShapeManifest(ulong shape)
        => CopyShapeGeometry<khaoz_geometry_manifest>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_MANIFEST);

    internal khaoz_geometry_face[] CopyShapeFaces(ulong shape)
        => CopyShapeGeometry<khaoz_geometry_face>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_FACE);

    internal khaoz_geometry_vertex[] CopyShapeVertices(ulong shape)
        => CopyShapeGeometry<khaoz_geometry_vertex>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_VERTEX);

    internal khaoz_geometry_triangle[] CopyShapeTriangles(ulong shape)
        => CopyShapeGeometry<khaoz_geometry_triangle>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_TRIANGLE);

    private T[] CopyShapeGeometry<T>(ulong shape, khaoz_geometry_kind kind) where T : unmanaged
    {
        using var read = EnterQuery();
        T[] records = [];
        CopyEvidence(shape, (uint)kind, shapeGeometry: true, ref records);
        return records;
    }

    internal khaoz_leaf_bounds[] CopyLiveLeafBounds()
    {
        using var read = EnterQuery();
        khaoz_leaf_bounds[] records = [];
        CopyTick((ulong)_geometryGeneration,
            (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_BOUNDS, ref records);
        return records;
    }

    internal ReadOnlySpan<khaoz_leaf_bounds> CopyLiveLeafBounds(ref khaoz_leaf_bounds[] records)
    {
        using var read = EnterQuery();
        return CopyTick((ulong)_geometryGeneration,
            (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_BOUNDS, ref records).Span;
    }

    private khaoz_operation_result Apply<T>(khaoz_operation_tag tag, T payload) where T : unmanaged
    {
        try
        {
            return PhysicsBatch.Apply(_native, tag, payload);
        }
        catch (PhysicsWorldException)
        {
            RefreshFaultState();
            throw;
        }
    }
}
