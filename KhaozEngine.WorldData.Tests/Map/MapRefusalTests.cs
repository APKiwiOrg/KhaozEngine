using System;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapRefusalTests
{
    [Fact]
    public void RefusalNamesAndNumbersMatchNativeFixture()
    {
        string[] lines = ["name\tnumber", .. Enum.GetNames<MapDocumentRefusal>().Select(name =>
            name + "\t" + ((int)Enum.Parse<MapDocumentRefusal>(name)).ToString(CultureInfo.InvariantCulture))];
        string? update = Environment.GetEnvironmentVariable("KE_MAP_REFUSALS_UPDATE");
        const string name = "refusals.tsv";
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', lines) + "\n");
            return;
        }

        Assert.Equal(lines, File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)));
    }
}
