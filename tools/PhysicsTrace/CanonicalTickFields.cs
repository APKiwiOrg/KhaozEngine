using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tools.PhysicsTrace;

internal readonly record struct TraceScalar(string Path, ulong Bits);

internal readonly record struct PhysicsTickRecord(ulong Tick, TraceScalar[] Fields)
{
    public byte[] Hash => CanonicalTickFields.Hash(this);
}

internal sealed record TraceFile(PhysicsTickRecord[] Ticks, ulong? RestoredTick = null);
internal readonly record struct TraceDifference(ulong Tick, string Path, ulong? Expected, ulong? Actual);

internal static class CanonicalTickFields
{
    internal static PhysicsTickRecord Capture(JoltPhysicsWorld world, ReadOnlySpan<khaoz_query_result> queries)
    {
        using var read = world.EnterQuery();
        var origin = world.Origin;
        var fields = new List<TraceScalar>
        {
            new("origin.x", Bits(origin.X)), new("origin.y", Bits(origin.Y)),
            new("origin.z", Bits(origin.Z)), new("staticGeneration", (ulong)world.StaticGeometryGeneration),
        };
        foreach (var body in world.ReadCompletedBodies().ToArray().OrderBy(static body => body.logical_id))
        {
            string path = FormattableString.Invariant($"body[{body.logical_id}]");
            AddVector(fields, path + ".position", body.pose.position);
            AddVector(fields, path + ".rotation", new khaoz_vec3
            {
                x = body.pose.orientation.x, y = body.pose.orientation.y, z = body.pose.orientation.z,
            });
            fields.Add(new(path + ".rotation.w", Bits(body.pose.orientation.w)));
            AddVector(fields, path + ".linear", body.linear_velocity);
            AddVector(fields, path + ".angular", body.angular_velocity);
            fields.Add(new(path + ".sleeping", body.sleeping));
        }

        AddSolverFields(fields, world.ReadTraceSettings());
        for (int index = 0; index < queries.Length; index++)
        {
            var result = queries[index];
            string path = FormattableString.Invariant($"query[{index}]");
            fields.Add(new(path + ".fields", result.fields));
            fields.Add(new(path + ".generation", result.generation));
            fields.Add(new(path + ".body", result.logical_id));
            fields.Add(new(path + ".mobility", result.mobility));
            fields.Add(new(path + ".leaf", result.leaf_id));
            fields.Add(new(path + ".feature", result.feature_id));
            fields.Add(new(path + ".distance", Bits(result.distance)));
            AddVector(fields, path + ".normal", result.normal);
            AddVector(fields, path + ".witness", result.witness);
        }

        var contacts = world.ReadCompletedContacts().ToArray();
        Array.Sort(contacts, static (a, b) => ContactKey(a).CompareTo(ContactKey(b)));
        for (int index = 0; index < contacts.Length; index++)
        {
            var row = contacts[index];
            string path = FormattableString.Invariant($"contact[{row.body_a},{row.body_b},{index}]");
            fields.Add(new(path + ".featureA", row.feature_a));
            fields.Add(new(path + ".featureB", row.feature_b));
            AddVector(fields, path + ".normal", row.normal, normalizeZero: true);
            AddVector(fields, path + ".witnessA", row.witness_a, normalizeZero: true);
            AddVector(fields, path + ".witnessB", row.witness_b, normalizeZero: true);
            fields.Add(new(path + ".penetration", ContactBits(row.penetration)));
            fields.Add(new(path + ".pointCount", row.point_count));
        }
        return new PhysicsTickRecord(world.CompletedTick, fields.ToArray());
    }

    private static void AddSolverFields(List<TraceScalar> fields, ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(uint) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != KhaozNative.KHAOZ_TRACE_SCHEMA_VERSION)
            throw new InvalidDataException("The solver trace field schema is unsupported.");

        data = data[sizeof(uint)..];
        int headerBytes = Unsafe.SizeOf<khaoz_trace_scalar_header>();
        while (!data.IsEmpty)
        {
            if (data.Length < headerBytes)
                throw new InvalidDataException("A solver trace field is truncated.");
            ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(data);
            uint width = BinaryPrimitives.ReadUInt32LittleEndian(data[sizeof(ulong)..]);
            uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(data[(sizeof(ulong) + sizeof(uint))..]);
            data = data[headerBytes..];
            if (reserved != 0 || width == 0 || width > data.Length)
                throw new InvalidDataException("A solver trace field has an invalid header.");
            fields.Add(new TraceScalar(Encoding.UTF8.GetString(data[..(int)width]), bits));
            data = data[(int)width..];
        }
    }

    internal static byte[] Hash(in PhysicsTickRecord tick)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bits = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bits, tick.Tick);
        hash.AppendData(bits);
        foreach (var field in tick.Fields)
        {
            byte[] name = Encoding.UTF8.GetBytes(field.Path);
            BinaryPrimitives.WriteUInt32LittleEndian(bits, (uint)name.Length);
            hash.AppendData(bits[..sizeof(uint)]);
            hash.AppendData(name);
            BinaryPrimitives.WriteUInt64LittleEndian(bits, field.Bits);
            hash.AppendData(bits);
        }
        return hash.GetHashAndReset();
    }

    internal static TraceDifference? FirstDifference(TraceFile expected, TraceFile actual)
    {
        int sharedTicks = Math.Min(expected.Ticks.Length, actual.Ticks.Length);
        for (int index = 0; index < sharedTicks; index++)
        {
            var a = expected.Ticks[index];
            var b = actual.Ticks[index];
            if (a.Tick != b.Tick)
                return new(Math.Min(a.Tick, b.Tick), "tick", a.Tick, b.Tick);
            var difference = CompareFields(a, b);
            if (difference is not null)
                return difference;
        }
        if (expected.Ticks.Length > sharedTicks)
            return new(expected.Ticks[sharedTicks].Tick, "tick", expected.Ticks[sharedTicks].Tick, null);
        if (actual.Ticks.Length > sharedTicks)
            return new(actual.Ticks[sharedTicks].Tick, "tick", null, actual.Ticks[sharedTicks].Tick);
        return null;
    }

    private static TraceDifference? CompareFields(in PhysicsTickRecord a, in PhysicsTickRecord b)
    {
        int shared = Math.Min(a.Fields.Length, b.Fields.Length);
        for (int index = 0; index < shared; index++)
        {
            var expected = a.Fields[index];
            var actual = b.Fields[index];
            if (expected.Path != actual.Path)
                return Find(b.Fields, expected.Path) is null
                    ? new(a.Tick, expected.Path, expected.Bits, null)
                    : new(a.Tick, actual.Path, Find(a.Fields.AsSpan(0, index), actual.Path), actual.Bits);
            if (expected.Bits != actual.Bits)
                return new(a.Tick, expected.Path, expected.Bits, actual.Bits);
        }
        if (a.Fields.Length > shared)
            return new(a.Tick, a.Fields[shared].Path, a.Fields[shared].Bits, null);
        if (b.Fields.Length > shared)
            return new(a.Tick, b.Fields[shared].Path, null, b.Fields[shared].Bits);
        return null;
    }

    private static ulong? Find(ReadOnlySpan<TraceScalar> fields, string path)
    {
        foreach (var field in fields)
            if (field.Path == path)
                return field.Bits;
        return null;
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    private static uint ContactBits(float value) => value == 0f ? 0u : Bits(value);

    private static void AddVector(List<TraceScalar> fields, string path, khaoz_vec3 value, bool normalizeZero = false)
    {
        fields.Add(new(path + ".x", normalizeZero ? ContactBits(value.x) : Bits(value.x)));
        fields.Add(new(path + ".y", normalizeZero ? ContactBits(value.y) : Bits(value.y)));
        fields.Add(new(path + ".z", normalizeZero ? ContactBits(value.z) : Bits(value.z)));
    }

    private static (ulong, ulong, uint, uint, (uint, uint, uint), (uint, uint, uint), (uint, uint, uint), uint, uint)
        ContactKey(khaoz_contact_record row) => (row.body_a, row.body_b, row.feature_a, row.feature_b,
            VectorKey(row.normal), VectorKey(row.witness_a), VectorKey(row.witness_b),
            ContactBits(row.penetration), row.point_count);

    private static (uint, uint, uint) VectorKey(khaoz_vec3 value) =>
        (ContactBits(value.x), ContactBits(value.y), ContactBits(value.z));
}
