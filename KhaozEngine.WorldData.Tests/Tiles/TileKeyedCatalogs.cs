using System;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Live catalogs for the steps whose archetype keys are one code point, empty or null.</summary>
internal static class TileKeyedCatalogs
{
    internal static string? Id(int key) => key switch
    {
        BakeOracle.NullKey => null,
        BakeOracle.EmptyKey => "",
        > char.MaxValue => char.ConvertFromUtf32(key),
        _ => ((char)key).ToString(),
    };

    internal static TileWorldCatalogs Load(int[] keys) => TileWorldCatalogs.LoadJson(JsonSerializer.Serialize(new
    {
        materials = Array.Empty<object>(),
        archetypes = keys.Select(key => new { id = Id(key), name = "keyed", meshRef = "keyed.glb" }),
    }), "keyed");

    /// <summary>Catalogs that already list these archetypes in this order stay, so that their next edit is a live one.</summary>
    internal static TileWorldCatalogs KeepOrLoad(TileWorldCatalogs catalogs, int[] keys) =>
        catalogs.Archetypes.Keys.SequenceEqual(keys.Select(key => Id(key)!)) ? catalogs : Load(keys);
}
