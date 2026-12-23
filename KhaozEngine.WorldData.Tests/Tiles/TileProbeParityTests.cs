using System;
using System.IO;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the live clearance probe with the captured answers of the arithmetic that this runtime takes.</summary>
public sealed class TileProbeParityTests
{
    [NativeFact]
    public void GenericTurnsAnswerInTheFormsThatThisRuntimeShows()
    {
        string form = (TileRuntimeMath.FusedSteps, TileRuntimeMath.SseInverse) switch
        {
            (false, false) => "cofactor",
            (true, false) => "fusedCofactor",
            (false, true) => "sse",
            (true, true) => "fusedSse",
        };
        using var forms = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, "clearance-forms.json")));
        Assert.Equal(3, forms.RootElement.GetArrayLength());
        foreach (JsonElement asked in forms.RootElement.EnumerateArray())
        {
            TileRowFrame expected = TileRowCodec.DecodeFrame(Convert.FromHexString(asked.GetProperty(form).GetString()!));
            TileRow[] actual = TileProbeRows.Answer(Convert.FromHexString(asked.GetProperty("input").GetString()!));
            Assert.Null(TileRowCodec.FirstDifference(expected, TileRowCodec.EncodeFrame(expected.Step, actual)));
        }
    }
}
