using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace KhaozEngine.Tools.PhysicsTrace;

internal abstract record PhysicsFixtureOp;
internal sealed record InstallBody(uint Id, byte Geometry, Vector3 Position, Vector3 Dimensions, float Mass,
    float SleepThreshold) : PhysicsFixtureOp;
internal sealed record EvictStatic(uint Id) : PhysicsFixtureOp;
internal sealed record RemoveDynamic(uint Id) : PhysicsFixtureOp;
internal sealed record SetVelocity(uint Id, Vector3 Velocity) : PhysicsFixtureOp;
internal sealed record InstallHinge(uint Id, uint Body, Vector3 Anchor, float Target) : PhysicsFixtureOp;
internal sealed record Retarget(uint Id, float Target) : PhysicsFixtureOp;
internal sealed record ReplaceMaterial(uint Id, float Friction, float Restitution) : PhysicsFixtureOp;
internal sealed record Rebase(Vector3 Origin) : PhysicsFixtureOp;
internal sealed record Ray(Vector3 Start, Vector3 Axis, float Range) : PhysicsFixtureOp;
internal sealed record Sweep(Vector3 Start, Vector3 Axis, float Range, float Radius, float Length) : PhysicsFixtureOp;
internal sealed record Advance(float Dt) : PhysicsFixtureOp;
internal sealed record Sample : PhysicsFixtureOp;
internal sealed record InstallHull(uint Id, Vector3 Position, Vector3[] Vertices) : PhysicsFixtureOp;

internal static class PhysicsFixtureStream
{
    private const uint Magic = 0x58464A4B;
    private const uint Schema = 2;

    internal static IReadOnlyList<PhysicsFixtureOp> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        uint magic = reader.ReadUInt32();
        uint schema = reader.ReadUInt32();
        if (magic != Magic || schema is < 1 or > Schema)
            throw new InvalidDataException("The fixture format is unsupported.");
        uint count = reader.ReadUInt32();
        var operations = new List<PhysicsFixtureOp>();
        for (uint index = 0; index < count; index++)
        {
            operations.Add(reader.ReadByte() switch
            {
                1 => new InstallBody(Id(), Geometry(), Vector(), Vector(), Scalar(), Scalar()),
                2 => new EvictStatic(Id()),
                3 => new RemoveDynamic(Id()),
                4 => new SetVelocity(Id(), Vector()),
                5 => new InstallHinge(Id(), Id(), Vector(), Scalar()),
                6 => new Retarget(Id(), Scalar()),
                7 => new ReplaceMaterial(Id(), Scalar(), Scalar()),
                8 => new Rebase(Vector()),
                9 => new Ray(Vector(), Vector(), Scalar()),
                10 => new Sweep(Vector(), Vector(), Scalar(), Scalar(), Scalar()),
                11 => new Advance(Scalar()),
                12 => new Sample(),
                13 when schema >= 2 => new InstallHull(Id(), Vector(), HullVertices()),
                _ => throw new InvalidDataException($"Unknown fixture operation at row {index}."),
            });
        }
        if (operations.Count == 0 || operations[^1] is not Sample || stream.ReadByte() != -1)
            throw new InvalidDataException("The fixture must end at its last declared tick.");
        return operations;

        Vector3[] HullVertices()
        {
            uint vertexCount = reader.ReadUInt32();
            if (vertexCount is < 4 or > ushort.MaxValue)
                throw new InvalidDataException("The fixture hull has an invalid vertex count.");
            var vertices = new Vector3[vertexCount];
            for (int index = 0; index < vertices.Length; index++)
                vertices[index] = Vector();
            return vertices;
        }

        uint Id()
        {
            uint value = reader.ReadUInt32();
            return value != 0 ? value : throw new InvalidDataException("Fixture identities start at one.");
        }

        byte Geometry()
        {
            byte shape = reader.ReadByte();
            return shape == 1 ? shape : throw new InvalidDataException("Unknown fixture geometry identity.");
        }

        float Scalar()
        {
            float value = reader.ReadSingle();
            return float.IsFinite(value) ? value : throw new InvalidDataException("A fixture scalar is nonfinite.");
        }

        Vector3 Vector() => new(Scalar(), Scalar(), Scalar());
    }
}
