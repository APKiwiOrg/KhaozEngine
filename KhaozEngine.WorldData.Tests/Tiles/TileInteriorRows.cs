using System;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the interiors with the collector of this checkout, and the fills with the frozen walk that KhaozEngine.Render.Tests holds against the shipping one.</summary>
internal static class TileInteriorRows
{
    private static readonly string[] CutNames = ["cell_metres", "base_y", "step_y"];

    private static readonly string[] RoomNames =
    [
        "southwest.x", "southwest.z", "southeast.x", "southeast.z", "northeast.x", "northeast.z", "northwest.x", "northwest.z",
        "floor_y", "ceiling_y", "roof_count",
    ];

    private static readonly string[] RoofNames =
        [.. from row in Enumerable.Range(1, 4) from column in Enumerable.Range(1, 4) select $"m{row}{column}", "sample_count"];

    private static readonly string[] FindingNames = ["code", "object_id", "archetype", "tile.x", "tile.z", "tile.plane"];

    private static readonly string[] FillNames =
        ["reason", "key.rx", "key.rz", "plane", "tile_count", "bounds.x", "bounds.z", "bounds.width", "bounds.height", "cut_off"];

    internal static TileRowFrame Replay(TileCommand command)
    {
        var answers = InteriorOracle.Read(command);
        if (TileChannelTables.Folder is { } folder) Write(folder, command, answers);
        return TileOracleTests.AssertRows(command, [.. answers.SelectMany(WaterChannelOracle.Frame)]);
    }

    private static void Write(string folder, TileCommand command, Channel[] answers)
    {
        if (command.Word(0) == InteriorOracle.CollectInteriors)
        {
            Table("interiors", CutNames, answer => [answer.Origin]);
            Table("rooms", RoomNames, answer => answer.Tables[0]);
            Table("roofs", RoofNames, answer => answer.Tables[1]);
            Table("findings", FindingNames, answer => answer.Tables[2]);
            return;
        }
        Table("fills", FillNames, answer => [answer.Origin]);
        Table("runs", ["x", "z", "length"], answer => answer.Tables[0]);

        void Table(string name, string[] columns, Func<Channel, TileRow[][]> rows) => TileChannelTables.Write(folder, command.Step, name,
            ["answer", .. columns], answers.SelectMany((channel, answer) => rows(channel).Select(row => ((int[])[answer], row))));
    }
}
