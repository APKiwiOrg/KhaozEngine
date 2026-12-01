using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    private ReadOnlyMemory<T> CopyTick<T>(ulong tick, khaoz_record_kind kind, ref T[] records) where T : unmanaged
        => CopyNativeRecords(tick, (uint)kind, shapeGeometry: false, ref records);

    private unsafe ReadOnlyMemory<T> CopyNativeRecords<T>(ulong address, uint kind, bool shapeGeometry, ref T[] records)
        where T : unmanaged
    {
        const int shortBuffer = (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        khaoz_counts counts = default;
        int status = ReadNativeRecords(address, kind, shapeGeometry, null, 0, &counts);
        if (status == 0)
        {
            RequireCopyCounts(0, counts);
            return default;
        }
        if (status != shortBuffer)
            PhysicsBatch.Check(status);
        if (counts.written != 0 || counts.required == 0 || counts.required > Array.MaxLength)
            throw new PhysicsWorldException(PhysicsWorldFailureReason.Internal, null, 0);

        uint capacity = counts.required;
        if (records.Length < capacity)
            records = new T[capacity];
        fixed (T* destination = records)
            PhysicsBatch.Check(ReadNativeRecords(address, kind, shapeGeometry, destination, capacity, &counts));
        RequireCopyCounts(capacity, counts);
        return records.AsMemory(0, (int)capacity);
    }

    private static void RequireCopyCounts(uint capacity, in khaoz_counts counts)
    {
        if (counts.required != capacity || counts.written != capacity)
            throw new PhysicsWorldException(PhysicsWorldFailureReason.Internal, null, 0);
    }

    private unsafe int ReadNativeRecords(ulong address, uint kind, bool shapeGeometry, void* destination,
        uint capacity, khaoz_counts* counts)
        => shapeGeometry
            ? _native.ReadShapeGeometry(address, kind, destination, capacity, counts)
            : _native.Read(address, (khaoz_record_kind)kind, destination, capacity, counts);
}
