using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Clearance solid steps through the shipping ClearanceSolid and ClearanceSamples.</summary>
internal static class TileSolidRows
{
    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation != SolidOracle.PrepareOperation) throw new InvalidDataException($"Unknown Clearance operation {operation}.");

        TileRow[][] meshes = TileMapParityTests.Many(payload, () =>
        {
            var mesh = new ClearanceMesh(TileGeometryRows.ReadPoints(payload), TileMapParityTests.Many(payload, payload.ReadInt32));
            float cellSize = payload.ReadSingle();
            uint products = payload.ReadUInt32();
            Vector3[] points = TileGeometryRows.ReadPoints(payload);
            TileRow[] samples = (products & SolidOracle.SamplesProduct) != 0 ? TileGeometryRows.SampleRows(mesh, cellSize) : [];
            TileRow[] solid = (products & SolidOracle.SolidProduct) != 0 ? SolidRows(mesh, cellSize, points) : [];
            return (TileRow[])[.. samples, .. solid];
        });
        if (payload.BaseStream.Position != payload.BaseStream.Length)
            throw new InvalidDataException("Trailing Clearance payload.");
        return TileOracleTests.AssertRows(command, [.. meshes.SelectMany(rows => rows)]);
    }

    private static TileRow[] SolidRows(ClearanceMesh mesh, float cellSize, Vector3[] points)
    {
        try
        {
            ClearanceSolid solid = ClearanceSolid.Build(mesh, cellSize);
            return [.. Outcome(null, null), .. points.Select(point => TileRow.Float(10, solid.DepthAt(point)))];
        }
        catch (ArgumentOutOfRangeException error)
        {
            return Outcome(error.ParamName, null);
        }
        catch (ClearanceTooLargeException error)
        {
            return Outcome(null, error.Cells);
        }
    }

    private static TileRow[] Outcome(string? parameter, long? cells) =>
    [
        new(7, TileFieldType.Bool, parameter is null && cells is null ? 1u : 0u),
        TileRow.String(8, TileFieldType.Utf8, parameter),
        new(9, TileFieldType.I64, (ulong)cells.GetValueOrDefault(), Present: cells is not null),
    ];
}
