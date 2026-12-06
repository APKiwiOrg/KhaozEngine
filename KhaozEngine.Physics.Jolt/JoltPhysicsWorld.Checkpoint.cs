using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;
using static KhaozEngine.Native.Interop.khaoz_checkpoint_shape_record;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    private const uint CheckpointMagic = 0x4D434A4B;
    private const uint CheckpointSchema = 1;
    private const int CheckpointHeaderBytes = 16;

    internal unsafe byte[] ReadCheckpoint()
    {
        using var read = _gate.EnterRead();
        RequireLive();
        khaoz_counts counts = default;
        int status = _native.ReadCheckpoint(null, 0, &counts);
        if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY || counts.required == 0)
            PhysicsBatch.Check(status);

        using var metadata = new MemoryStream();
        using (var writer = new BinaryWriter(metadata, System.Text.Encoding.UTF8, leaveOpen: true))
            WriteCheckpointMetadata(writer);

        int nativeBytes = checked((int)counts.required);
        int metadataBytes = checked((int)metadata.Length);
        int hashStart = checked(CheckpointHeaderBytes + nativeBytes + metadataBytes);
        byte[] checkpoint = new byte[checked(hashStart + SHA256.HashSizeInBytes)];
        BinaryPrimitives.WriteUInt32LittleEndian(checkpoint, CheckpointMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(checkpoint.AsSpan(4), CheckpointSchema);
        BinaryPrimitives.WriteInt32LittleEndian(checkpoint.AsSpan(8), nativeBytes);
        BinaryPrimitives.WriteInt32LittleEndian(checkpoint.AsSpan(12), metadataBytes);
        fixed (byte* start = checkpoint)
        {
            PhysicsBatch.Check(_native.ReadCheckpoint(start + CheckpointHeaderBytes, (uint)nativeBytes, &counts));
            if (counts.written != (uint)nativeBytes)
                throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        }
        metadata.GetBuffer().AsSpan(0, metadataBytes).CopyTo(checkpoint.AsSpan(CheckpointHeaderBytes + nativeBytes));
        SHA256.HashData(checkpoint.AsSpan(0, hashStart), checkpoint.AsSpan(hashStart));
        return checkpoint;
    }

    internal static JoltPhysicsWorld Restore(ReadOnlySpan<byte> checkpoint)
    {
        if (checkpoint.Length < CheckpointHeaderBytes + SHA256.HashSizeInBytes)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Truncated);
        if (BinaryPrimitives.ReadUInt32LittleEndian(checkpoint) != CheckpointMagic)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        if (BinaryPrimitives.ReadUInt32LittleEndian(checkpoint[4..]) != CheckpointSchema)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.WrongSchema);
        int nativeBytes = BinaryPrimitives.ReadInt32LittleEndian(checkpoint[8..]);
        int metadataBytes = BinaryPrimitives.ReadInt32LittleEndian(checkpoint[12..]);
        if (nativeBytes <= 0 || metadataBytes <= 0)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        int hashStart = checkpoint.Length - SHA256.HashSizeInBytes;
        long declaredEnd = (long)CheckpointHeaderBytes + nativeBytes + metadataBytes;
        if (declaredEnd > hashStart)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Truncated);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(checkpoint[..hashStart], hash);
        if (declaredEnd != hashStart || !hash.SequenceEqual(checkpoint[hashStart..]))
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);

        var handle = NativeWorldHandle.Restore(checkpoint.Slice(CheckpointHeaderBytes, nativeBytes));
        try
        {
            var world = new JoltPhysicsWorld(handle, evidenceReadInterceptor: null);
            using var metadata = new MemoryStream(checkpoint.Slice(CheckpointHeaderBytes + nativeBytes, metadataBytes).ToArray(),
                writable: false);
            using var reader = new BinaryReader(metadata);
            using var write = world._gate.EnterWrite();
            world.RestoreCheckpointMetadata(reader);
            return world;
        }
        catch (EndOfStreamException)
        {
            handle.Dispose();
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private void WriteCheckpointMetadata(BinaryWriter writer)
    {
        writer.Write(_evidence.Tick);
        writer.Write(_geometryGeneration);
        writer.Write(_staticGeneration);
        writer.Write(_origin.X);
        writer.Write(_origin.Y);
        writer.Write(_origin.Z);
        writer.Write(_nextBodyId);
        writer.Write(_nextConstraintId);
        writer.Write(_statics.Count);
        foreach (var (id, install) in _statics.OrderBy(static row => row.Key))
            WriteInstall(id, install);
        writer.Write(_dynamics.Count);
        foreach (var (id, installed) in _dynamics.OrderBy(static row => row.Key))
        {
            WriteInstall(id, installed.Shape);
            writer.Write(installed.Mobility);
        }

        writer.Write(_constraints.Count);
        foreach (var (id, entry) in _constraints.OrderBy(static row => row.Key))
        {
            writer.Write(id);
            writer.Write(entry.Token);
            writer.Write(entry.A?.Value ?? 0);
            writer.Write(entry.B?.Value ?? 0);
            writer.Write(entry.Driven ? (byte)1 : (byte)0);
        }

        void WriteInstall(int id, khaoz_installed_shape shape)
        {
            writer.Write(id);
            writer.Write(shape.body);
            writer.Write(shape.shape);
            writer.Write(shape.generation);
        }
    }

    private unsafe void RestoreCheckpointMetadata(BinaryReader reader)
    {
        ulong tick = reader.ReadUInt64();
        _geometryGeneration = reader.ReadInt64();
        _staticGeneration = reader.ReadInt64();
        var savedOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        _nextBodyId = reader.ReadInt32();
        _nextConstraintId = reader.ReadInt32();
        if (_geometryGeneration < 0 || _staticGeneration < 0 || _staticGeneration > _geometryGeneration ||
            tick > (ulong)_geometryGeneration || _nextBodyId <= 0 || _nextConstraintId <= 0 || !PhysicsAabb.Finite(savedOrigin))
            throw Corrupt();

        khaoz_vec3 nativeOrigin = default;
        khaoz_counts counts = default;
        int originStatus = _native.Read((ulong)_geometryGeneration, khaoz_record_kind.KHAOZ_RECORD_LIVE_ORIGIN,
            &nativeOrigin, 1, &counts);
        if (originStatus == (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE) throw Corrupt();
        PhysicsBatch.Check(originStatus);
        if (counts.written != 1 || counts.required != 1 || Vector(nativeOrigin) != savedOrigin)
            throw Corrupt();
        _origin = Vector(nativeOrigin);

        int statics = ReadCount(28);
        for (int row = 0; row < statics; row++)
        {
            var (id, install) = ReadInstall();
            ValidateInstall(id, install, (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC);
            if (!_statics.TryAdd(id, install))
                throw Corrupt();
        }

        int dynamics = ReadCount(32);
        for (int row = 0; row < dynamics; row++)
        {
            var (id, install) = ReadInstall();
            uint mobility = reader.ReadUInt32();
            if (mobility is not ((uint)khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC or (uint)khaoz_mobility.KHAOZ_MOBILITY_DYNAMIC) ||
                _statics.ContainsKey(id))
                throw Corrupt();
            ValidateInstall(id, install, mobility);
            if (!_dynamics.TryAdd(id, (install, mobility)))
                throw Corrupt();
        }

        int constraints = ReadCount(21);
        for (int row = 0; row < constraints; row++)
        {
            int id = reader.ReadInt32();
            ulong token = _native.RebindCheckpoint(reader.ReadUInt64());
            int a = reader.ReadInt32(), b = reader.ReadInt32();
            byte driven = reader.ReadByte();
            if (id <= 0 || id >= _nextConstraintId || (a == 0 && b == 0) || driven > 1 ||
                (a != 0 && !_dynamics.ContainsKey(a)) || (b != 0 && !_dynamics.ContainsKey(b)) ||
                !_constraints.TryAdd(id, new ConstraintOwner(token, Body(a), Body(b), driven != 0)))
                throw Corrupt();
        }

        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw Corrupt();
        RestoreAuthoredSources();
        if (!_proofEvidence.TryStageRows(CopyLiveLeafEvidence(), _geometryGeneration, out var staged))
            throw new PhysicsEvidencePublicationException(tick, _geometryGeneration);
        var bodies = CopyTick(tick, khaoz_record_kind.KHAOZ_RECORD_BODY, ref _completedReadback.Bodies);
        var contacts = CopyTick(tick, khaoz_record_kind.KHAOZ_RECORD_CONTACT, ref _completedReadback.Contacts);
        _proofEvidence.Published(_geometryGeneration, staged);
        _evidence = new TickEvidence(tick, bodies, contacts);

        int ReadCount(int width)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > (reader.BaseStream.Length - reader.BaseStream.Position) / width)
                throw Corrupt();
            return count;
        }

        (int, khaoz_installed_shape) ReadInstall()
        {
            int id = reader.ReadInt32();
            ulong body = _native.RebindCheckpoint(reader.ReadUInt64());
            ulong shape = _native.RebindCheckpoint(reader.ReadUInt64());
            ulong revision = reader.ReadUInt64();
            if (id <= 0 || id >= _nextBodyId || revision > (ulong)_geometryGeneration)
                throw Corrupt();
            return (id, new khaoz_installed_shape { body = body, shape = shape, generation = revision });
        }

        void ValidateInstall(int id, in khaoz_installed_shape install, uint mobility)
        {
            int status = _native.ValidateCheckpointBody(new khaoz_checkpoint_body_binding
            {
                body = install.body,
                shape = install.shape,
                logical_id = (ulong)id,
                mobility = mobility,
            });
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)
                throw new PhysicsEvidencePublicationException(tick, _geometryGeneration);
            PhysicsBatch.Check(status);
        }

        static DynamicBodyHandle? Body(int id) => id == 0 ? null : new DynamicBodyHandle(id);
        static PhysicsCheckpointException Corrupt() => new(PhysicsCheckpointFailure.Corrupt);
    }

    private void RestoreAuthoredSources()
    {
        foreach (var install in _statics.Values)
            RestoreAuthoredShape(install.shape);
        foreach (var installed in _dynamics.Values)
            RestoreAuthoredShape(installed.Shape.shape);
    }

    private void RestoreAuthoredShape(ulong shape)
    {
        var leaves = CopyCheckpointShape<khaoz_shape_leaf_desc>(shape, KHAOZ_CHECKPOINT_SHAPE_LEAF);
        if (leaves.Length == 0)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);

        khaoz_vec3[]? vertices = null;
        uint[]? indices = null;
        var sources = new JoltAuthoredSource[leaves.Length];
        for (int i = 0; i < leaves.Length; i++)
        {
            var leaf = leaves[i];
            var kind = (khaoz_shape_kind)leaf.kind;
            if (kind is not (khaoz_shape_kind.KHAOZ_SHAPE_HULL or khaoz_shape_kind.KHAOZ_SHAPE_MESH))
                continue;
            vertices ??= CopyCheckpointShape<khaoz_vec3>(shape, KHAOZ_CHECKPOINT_SHAPE_VERTEX);
            var points = Array.ConvertAll(ShapeRows(vertices, leaf.first_vertex, leaf.vertex_count), Vector);
            if (kind == khaoz_shape_kind.KHAOZ_SHAPE_HULL)
            {
                sources[i] = JoltAuthoredSource.Capture(new ConvexHullShape(points));
                continue;
            }

            indices ??= CopyCheckpointShape<uint>(shape, KHAOZ_CHECKPOINT_SHAPE_INDEX);
            var triangles = Array.ConvertAll(ShapeRows(indices, leaf.first_index, leaf.index_count), static index => (int)index);
            sources[i] = JoltAuthoredSource.Capture(new TriangleMeshShape(points, triangles));
        }
        _proofEvidence.RegisterSource(shape, sources);
    }

    private static T[] ShapeRows<T>(T[] rows, uint first, uint count)
    {
        if (first > rows.Length || count > (uint)rows.Length - first)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        return rows.AsSpan((int)first, (int)count).ToArray();
    }

    private unsafe T[] CopyCheckpointShape<T>(ulong shape, khaoz_checkpoint_shape_record kind) where T : unmanaged
    {
        const int shortBuffer = (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        khaoz_counts counts = default;
        int status = _native.ReadCheckpointShape(shape, kind, null, 0, &counts);
        if (status == 0 && counts.required == 0 && counts.written == 0)
            return [];
        if (status != shortBuffer || counts.written != 0 || counts.required == 0 || counts.required > Array.MaxLength)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);

        uint capacity = counts.required;
        var rows = new T[capacity];
        fixed (T* destination = rows)
            status = _native.ReadCheckpointShape(shape, kind, destination, capacity, &counts);
        if (status != 0 || counts.required != capacity || counts.written != capacity)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt);
        return rows;
    }

}
