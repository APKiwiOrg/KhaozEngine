using System;
using System.IO;

namespace JoltSpike.Cost;

internal sealed record PhysicsCostRecipe(string Schema, int RateHz, int WarmTicks, int ManagedAgents,
    float TileEdgeMetres, int TileCountPerAxis, int ActiveDynamics, string[] Cases)
{
    internal static PhysicsCostRecipe Read(string path) => Read(File.ReadAllBytes(path));

    internal static PhysicsCostRecipe Read(ReadOnlySpan<byte> source)
    {
        var recipe = CostFixtures.Read<PhysicsCostRecipe>(source);
        if (recipe.Schema != "khaozengine.jolt.physics-cost.v1" || recipe.RateHz != 60 ||
            recipe.WarmTicks is < 1 or > 1200 || recipe.ManagedAgents != 8 || recipe.TileEdgeMetres != 4 ||
            recipe.TileCountPerAxis != 8 || recipe.ActiveDynamics != 64 ||
            recipe.Cases is not ["tile", "active-dynamics"])
            throw new InvalidDataException("The physics workload differs from the frozen recipe.");
        return recipe;
    }
}
