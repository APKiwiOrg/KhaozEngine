using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapTypeTableTests
{
    [Fact]
    public void NativeTypeTableMatchesTheSerializer() => Matches("root_types.inc", MapTypeTable.Write());

    [Fact]
    public void NativeSchemaTableMatchesTheSchema() => Matches("root_schema.inc", MapSchemaTable.Write());

    static void Matches(string name, string table)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_TYPES_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), table);
            return;
        }

        string committed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name));
        Assert.Equal(table, committed.ReplaceLineEndings("\n"));
    }
}
