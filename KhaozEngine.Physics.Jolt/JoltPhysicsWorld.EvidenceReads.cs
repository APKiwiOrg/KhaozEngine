using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    internal unsafe delegate int EvidenceReadInterceptor(bool shape, uint kind, void* payload,
        int status, ref khaoz_counts counts);

    internal void InvalidateProofCaptureForTests()
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        _proofEvidence.InvalidateCaptureForTests();
    }

    private ReadOnlySpan<khaoz_leaf_evidence> CopyPendingLeafEvidence(ulong tick, ref khaoz_leaf_evidence[] records) =>
        CopyTick(tick, (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_EVIDENCE, ref records).Span;

    private ReadOnlySpan<khaoz_leaf_evidence> CopyRebaseLeafEvidence(Vector3 origin, ref khaoz_leaf_evidence[] records) =>
        CopyEvidence((ulong)_geometryGeneration, (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_REBASE_LEAF_EVIDENCE,
            shapeGeometry: false, ref records, previewOrigin: PhysicsBatch.Vector(origin)).Span;

    internal khaoz_leaf_evidence[] CopyLiveLeafEvidence()
    {
        khaoz_leaf_evidence[] records = [];
        return CopyLiveLeafEvidence(ref records).ToArray();
    }

    private ReadOnlySpan<khaoz_leaf_evidence> CopyLiveLeafEvidence(ref khaoz_leaf_evidence[] records)
    {
        using var read = EnterQuery();
        return CopyTick((ulong)_geometryGeneration,
            (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, ref records).Span;
    }

    private ReadOnlyMemory<T> CopyTick<T>(ulong tick, khaoz_record_kind kind, ref T[] records) where T : unmanaged =>
        CopyEvidence(tick, (uint)kind, shapeGeometry: false, ref records);

    private unsafe ReadOnlyMemory<T> CopyEvidence<T>(ulong address, uint kind, bool shapeGeometry, ref T[] records,
        khaoz_vec3? previewOrigin = null) where T : unmanaged
    {
        const int shortBuffer = (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        khaoz_counts counts = default;
        // A rebase preview visits all bodies even for a size probe.
        uint capacity = previewOrigin.HasValue ? (uint)records.Length : 0;
        int status;
        fixed (T* destination = records)
            status = ReadEvidence(address, kind, shapeGeometry, capacity == 0 ? null : destination, capacity, ref counts, previewOrigin);
        if (status == 0)
        {
            if (counts.written != counts.required || counts.written > capacity)
                throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);
            return counts.written == 0 ? default : records.AsMemory(0, (int)counts.written);
        }
        if (status != shortBuffer) PhysicsBatch.Check(status);
        if (counts.written != 0 || counts.required <= capacity || counts.required > Array.MaxLength)
            throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);

        capacity = counts.required;
        if (records.Length < capacity)
            records = new T[capacity];
        counts = default;
        fixed (T* destination = records)
            status = ReadEvidence(address, kind, shapeGeometry, destination, capacity, ref counts, previewOrigin);
        if (status == shortBuffer)
            throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);
        PhysicsBatch.Check(status);
        RequireCopyCounts(capacity, counts);
        return records.AsMemory(0, (int)capacity);
    }

    private static void RequireCopyCounts(uint capacity, in khaoz_counts counts)
    {
        if (counts.required != capacity || counts.written != capacity)
            throw new PhysicsEvidencePublicationException(capacity, counts.written, counts.required);
    }

    private unsafe int ReadEvidence(ulong address, uint kind, bool shapeGeometry, void* payload, uint capacity,
        ref khaoz_counts counts, khaoz_vec3? previewOrigin)
    {
        int status;
        fixed (khaoz_counts* output = &counts)
        {
            if (previewOrigin is { } origin)
            {
                khaoz_rebase_evidence request = new() { origin = origin, rows = (khaoz_leaf_evidence*)payload };
                status = _native.Read(address, (khaoz_record_kind)kind, &request, capacity, output);
            }
            else if (shapeGeometry)
                status = KhaozNative.khaoz_physics_shape_geometry(_native.Token, address, kind, payload, capacity, output);
            else
                status = _native.Read(address, (khaoz_record_kind)kind, payload, capacity, output);
        }
        GC.KeepAlive(_native);
        return _evidenceReadInterceptor is { } intercept
            ? intercept(shapeGeometry, kind, payload, status, ref counts)
            : status;
    }
}
