using System;

namespace KhaozEngine.TileWorld;

/// <summary>For P5b. A tool in C++ reads the version of the running step and gives whole blocks for the layers that it changed.</summary>
internal readonly record struct TileToolLayer(RegionCoord Region, int Plane, int Layer, TileNativeBlock? Read, TileNativeBlock Made);

/// <summary>For P5b. An object that a tool wants placed. C# gives the id and adds it like any other.</summary>
internal readonly record struct TileToolObject(string ArchetypeId, int X, int Z, int Plane, int Rotation, string[]? Tags);

/// <summary>For P5b. A marker that a tool wants set, which takes the place of one with its name.</summary>
internal readonly record struct TileToolMarker(string Name, int X, int Z, int Plane, string[]? Tags);

internal static class TileToolResult
{
    /// <summary>Puts the result into the world, inside a step. Refuses a layer whose block is not the one that the tool read.</summary>
    internal static void Install(TileWorldDocument document, ReadOnlySpan<TileToolLayer> layers, ReadOnlySpan<TileToolObject> objects,
        ReadOnlySpan<TileToolMarker> markers) => throw null!;
}
