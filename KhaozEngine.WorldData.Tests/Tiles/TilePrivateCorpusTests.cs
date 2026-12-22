using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TilePrivateCorpusTests
{
    [Fact]
    [Trait("Category", "Diagnostic")]
    public void CompareSuppliedCorpus()
    {
        string input = Environment.GetEnvironmentVariable("M5_TILE_CORPUS") ?? "";
        string output = Environment.GetEnvironmentVariable("M5_TILE_OUT") ?? "";
        var receipt = TileFormatCorpus.Compare(input, output);
        Assert.NotEmpty(receipt.Worlds);
        using var file = new FileStream(Path.Combine(output, "receipt.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, receipt);
    }
}
