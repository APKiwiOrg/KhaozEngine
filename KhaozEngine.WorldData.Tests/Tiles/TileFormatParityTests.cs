using System;
using System.IO;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileFormatParityTests
{
    internal static TileCommand[] Cases(string root)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "format1", "cases.json"));
        using var cases = JsonDocument.Parse(bytes);
        var commands = new TileCommand[cases.RootElement.GetArrayLength()];
        int i = 0;
        foreach (JsonElement item in cases.RootElement.EnumerateArray())
        {
            string json = item.GetProperty("json").GetString()!;
            using var document = JsonDocument.Parse(json);
            JsonElement manifest = document.RootElement;
            string? id = manifest.GetProperty("id").GetString();
            if (manifest.GetProperty("formatVersion").GetInt32() != 1 || string.IsNullOrWhiteSpace(id) ||
                manifest.GetPropertyCount() != 2)
                throw new InvalidDataException("The minimal manifest fixture must exercise the omitted format 1 defaults.");
            commands[i++] = TileOracleInput.Manifest(item.GetProperty("step").GetUInt32(), Encoding.UTF8.GetBytes(json), id);
        }
        return commands;
    }

    [Fact]
    public void MinimalManifestUsesTheFormat1Defaults()
    {
        TileCommand fixture = Assert.Single(Cases(TileOracleRunner.FixtureRoot));
        Assert.Equal(2001u, fixture.Step);
        TileOracleTests.CheckPending(fixture);
    }
}
