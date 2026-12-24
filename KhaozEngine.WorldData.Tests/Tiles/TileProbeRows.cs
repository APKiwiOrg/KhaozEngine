using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Clearance probe steps through the shipping ClearanceProbe and the Matrix4x4.Invert behind it.</summary>
internal static class TileProbeRows
{
    internal static TileRowFrame Replay(TileCommand command) => TileOracleTests.AssertRows(command, Answer(command.Payload));

    internal static TileRow[] Answer(byte[] command)
    {
        using var payload = new BinaryReader(new MemoryStream(command));
        uint operation = payload.ReadUInt32();
        TileRow[][] rows = TileMapParityTests.Many(payload, () => operation switch
        {
            ProbeOracle.BoundsOperation => BoundsRows(payload),
            ProbeOracle.InvertOperation => InverseRows(ReadMatrix(payload)),
            ProbeOracle.ProbeOperation => ProbeRows(payload),
            _ => throw new InvalidDataException($"Unknown Clearance operation {operation}."),
        });
        if (payload.BaseStream.Position != payload.BaseStream.Length)
            throw new InvalidDataException("Trailing Clearance payload.");
        return [.. rows.SelectMany(row => row)];
    }

    private static ClearanceMesh ReadMesh(BinaryReader payload) =>
        new(TileGeometryRows.ReadPoints(payload), TileMapParityTests.Many(payload, payload.ReadInt32));

    private static Matrix4x4 ReadMatrix(BinaryReader payload)
    {
        Matrix4x4 matrix = default;
        for (int i = 0; i < 16; i++) matrix[i / 4, i % 4] = payload.ReadSingle();
        return matrix;
    }

    private static TileRow[] BoundsRows(BinaryReader payload)
    {
        ClearanceMesh mesh = ReadMesh(payload);
        return [.. TileMapParityTests.Many(payload, () => ReadMatrix(payload)).SelectMany(toWorld =>
        {
            var (min, max) = ClearanceProbe.PlanarBounds(mesh.Min, mesh.Max, toWorld);
            return (TileRow[])[TileRow.Float(1, min.X), TileRow.Float(2, min.Y), TileRow.Float(3, max.X), TileRow.Float(4, max.Y)];
        })];
    }

    private static TileRow[] InverseRows(Matrix4x4 matrix) => Matrix4x4.Invert(matrix, out Matrix4x4 inverse)
        ? [new(1, TileFieldType.Bool, 1), .. Enumerable.Range(0, 16).Select(i => TileRow.Float((uint)i + 2, inverse[i / 4, i % 4]))]
        : [new(1, TileFieldType.Bool, 0)];

    private static TileRow[] ProbeRows(BinaryReader payload)
    {
        var subject = ClearanceSamples.Build(ReadMesh(payload), payload.ReadSingle());
        Matrix4x4 subjectToWorld = ReadMatrix(payload);
        var obstacle = ClearanceSolid.Build(ReadMesh(payload), payload.ReadSingle());
        Matrix4x4 obstacleToWorld = ReadMatrix(payload);
        return [.. TileMapParityTests.Many(payload, payload.ReadSingle)
            .SelectMany(tolerance => FoundRows(() => ClearanceProbe.Deepest(subject, subjectToWorld, obstacle, obstacleToWorld, tolerance)))];
    }

    private static TileRow[] FoundRows(Func<ClearancePenetration?> probe)
    {
        try
        {
            return probe() is not { } deepest ? [.. Inverted(null), new(3, TileFieldType.Bool, 0)] :
            [
                .. Inverted(null), new(3, TileFieldType.Bool, 1), TileRow.Float(4, deepest.Depth),
                TileRow.Float(5, deepest.WorldPoint.X), TileRow.Float(6, deepest.WorldPoint.Y), TileRow.Float(7, deepest.WorldPoint.Z),
            ];
        }
        catch (ArgumentException error)
        {
            return Inverted(error.ParamName);
        }
    }

    private static TileRow[] Inverted(string? parameter) =>
        [new(1, TileFieldType.Bool, parameter is null ? 1u : 0u), TileRow.String(2, TileFieldType.Utf8, parameter)];
}
