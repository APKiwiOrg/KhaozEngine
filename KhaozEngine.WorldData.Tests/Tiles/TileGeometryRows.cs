using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Clearance geometry steps through the shipping ClearanceMesh and ClearanceSamples.</summary>
internal static class TileGeometryRows
{
    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation is not (GeometryOracle.ValidateOperation or GeometryOracle.SampleOperation))
            throw new InvalidDataException($"Unknown Clearance operation {operation}.");

        TileRow[][] meshes = TileMapParityTests.Many(payload, () =>
        {
            Vector3[] positions = ReadPoints(payload);
            int[] indices = TileMapParityTests.Many(payload, payload.ReadInt32);
            if (operation == GeometryOracle.ValidateOperation) return MeshRows(positions, indices);
            var mesh = new ClearanceMesh(positions, indices);
            return TileMapParityTests.Many(payload, payload.ReadSingle).SelectMany(pitch => SampleRows(mesh, pitch)).ToArray();
        });
        if (payload.BaseStream.Position != payload.BaseStream.Length)
            throw new InvalidDataException("Trailing Clearance payload.");
        return TileOracleTests.AssertRows(command, [.. meshes.SelectMany(rows => rows)]);
    }

    internal static Vector3[] ReadPoints(BinaryReader payload) =>
        TileMapParityTests.Many(payload, () => new Vector3(payload.ReadSingle(), payload.ReadSingle(), payload.ReadSingle()));

    private static TileRow[] MeshRows(Vector3[] positions, int[] indices)
    {
        if (RefusedParameter(positions, indices, out ClearanceMesh? mesh) is { } parameter)
        {
            int element = FirstAtFault(parameter, positions, indices);
            return
            [
                new(1, TileFieldType.Bool, 0),
                TileRow.String(2, TileFieldType.Utf8, parameter),
                new(3, TileFieldType.U32, (uint)element, Present: element >= 0),
            ];
        }
        return
        [
            new(1, TileFieldType.Bool, 1),
            TileRow.String(2, TileFieldType.Utf8, null),
            new(3, TileFieldType.U32, Present: false),
            .. Vector(4, mesh!.Min),
            .. Vector(7, mesh.Max),
            new(10, TileFieldType.U32, (uint)mesh.Positions.Count),
            .. mesh.Positions.SelectMany(position => Vector(11, position)),
            new(14, TileFieldType.U32, (uint)mesh.Indices.Count),
            .. mesh.Indices.Select(index => new TileRow(15, TileFieldType.I32, (uint)index)),
        ];
    }

    internal static TileRow[] SampleRows(ClearanceMesh mesh, float pitch)
    {
        IReadOnlyList<Vector3> points;
        try
        {
            points = ClearanceSamples.Build(mesh, pitch).Points;
        }
        catch (ArgumentOutOfRangeException error)
        {
            return [new(1, TileFieldType.Bool, 0), TileRow.String(2, TileFieldType.Utf8, error.ParamName)];
        }
        return
        [
            new(1, TileFieldType.Bool, 1),
            TileRow.String(2, TileFieldType.Utf8, null),
            new(3, TileFieldType.U32, (uint)points.Count),
            .. points.SelectMany(point => Vector(4, point)),
        ];
    }

    private static string? RefusedParameter(Vector3[] positions, int[] indices, out ClearanceMesh? mesh)
    {
        mesh = null;
        try
        {
            mesh = new ClearanceMesh(positions, indices);
            return null;
        }
        catch (ArgumentException error) when (error.GetType() == typeof(ArgumentException))
        {
            return error.ParamName;
        }
    }

    /// <summary>The first element that the primitive refuses on its own, because its exception names one only in the message.</summary>
    private static int FirstAtFault(string parameter, Vector3[] positions, int[] indices)
    {
        if (parameter == "positions")
            return Array.FindIndex(positions, position => RefusedParameter([position], [0, 0, 0], out _) is not null);
        return indices.Length % 3 != 0 ? -1
            : Array.FindIndex(indices, index => RefusedParameter(positions, [index, index, index], out _) is not null);
    }

    private static TileRow[] Vector(uint first, Vector3 value) =>
        [TileRow.Float(first, value.X), TileRow.Float(first + 1, value.Y), TileRow.Float(first + 2, value.Z)];
}
