using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    internal unsafe delegate int EvidenceReadInterceptor(bool shape, uint kind, void* payload,
        int status, ref khaoz_counts counts);

    internal khaoz_leaf_bounds[] CopyPendingLeafBounds(ulong tick) =>
        CopyTick<khaoz_leaf_bounds>(tick, (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_BOUNDS);

    internal khaoz_leaf_bounds[] CopyRebaseLeafBounds(Vector3 origin) =>
        CopyEvidence<khaoz_leaf_bounds>(0, (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_BOUNDS,
            shapeGeometry: false, previewOrigin: PhysicsBatch.Vector(origin));

    private T[] CopyTick<T>(ulong tick, khaoz_record_kind kind) where T : unmanaged =>
        CopyEvidence<T>(tick, (uint)kind, shapeGeometry: false);

    private unsafe T[] CopyEvidence<T>(ulong address, uint kind, bool shapeGeometry,
        khaoz_vec3? previewOrigin = null) where T : unmanaged
    {
        const int shortBuffer = (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        khaoz_counts counts = default;
        int status = ReadEvidence(address, kind, shapeGeometry, null, 0, ref counts, previewOrigin);
        if (status == 0)
        {
            RequireCopyCounts(0, counts);
            return [];
        }
        if (status != shortBuffer) PhysicsBatch.Check(status);
        if (counts.written != 0 || counts.required == 0 || counts.required > Array.MaxLength)
            throw new PhysicsEvidencePublicationException(0, counts.written, counts.required);

        uint capacity = counts.required;
        var records = new T[capacity];
        counts = default;
        fixed (T* destination = records)
            status = ReadEvidence(address, kind, shapeGeometry, destination, capacity, ref counts, previewOrigin);
        if (status == shortBuffer)
            throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);
        PhysicsBatch.Check(status);
        RequireCopyCounts(capacity, counts);
        return records;
    }

    private static void RequireCopyCounts(uint capacity, in khaoz_counts counts)
    {
        if (counts.required != capacity || counts.written != capacity)
            throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);
    }

    private unsafe int ReadEvidence(ulong address, uint kind, bool shapeGeometry, void* payload, uint capacity,
        ref khaoz_counts counts, khaoz_vec3? previewOrigin)
    {
#if KHAOZ_MANAGED_COST_PROBES
        long copying = JoltCostScope.Mark();
#endif
        int status;
        fixed (khaoz_counts* output = &counts)
        {
            if (previewOrigin is { } origin)
                status = KhaozNative.khaoz_physics_preview_rebase(_native.Token, origin, (khaoz_leaf_bounds*)payload,
                    capacity, output);
            else if (shapeGeometry)
                status = KhaozNative.khaoz_physics_shape_geometry(_native.Token, address, kind, payload, capacity, output);
            else
                status = _native.Read(address, (khaoz_record_kind)kind, payload, capacity, output);
        }
#if KHAOZ_MANAGED_COST_PROBES
        JoltCostScope.Copied(copying);
#endif
        GC.KeepAlive(_native);
        return _evidenceReadInterceptor is { } intercept
            ? intercept(shapeGeometry, kind, payload, status, ref counts)
            : status;
    }
}
