namespace KhaozEngine.Tests.WorldData.MapScenes;

internal sealed record MapScenesPart(string Product, string Part, string Value, string? Rows = null)
{
    internal string Record(string map) => $"{map}\t{Product}\t{Part}\t{Value}";
    internal static MapScenesPart Trace(string product, string part, MapScenesWriter writer) =>
        new(product, part, writer.Digest(), writer.Rows);
}
