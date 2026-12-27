using System;
using System.Linq;
using System.Reflection;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldWriteClockTests
{
    [Fact]
    public void EachPublicWriterHasAClockCaseOrAnExistingWitness()
    {
        Check<TileWorldDocument>(
            "Id DisplayName TileSize PlaneCount PlaneHeight NextObjectId",
            "GetOrCreateRegion RemoveRegion DeleteRegion SetUnderlay SetOverlay SetOverlayShape SetOverlayRotation SetSettings SetCornerHeightCm TrySetCornerHeightCm FillDerivedHeights SetFoliageLayer RemoveFoliageLayer SetClearance AllocateObjectId AddObject RemoveObject MoveObject SetMarker RemoveMarker",
            "GetRegion RegionAt RequireRegion RegionsTouching GetUnderlay GetOverlay GetOverlayShape GetOverlayRotation GetSettings CornerHeight CornerHeightCm HeightAt GetFoliageLayer FindObject FindMarker ObjectsIn AllObjects AllMarkers RebuildObjectIndex");
        Check<TileRegion>("Dirty", "Trim", "Plane");
        Check<TilePlaneData>("Heights Underlay Overlay OverlayShape OverlayRotation Settings", "Trim", "Index Copy");
        Check<TileObject>("Id ArchetypeId X Z Plane Rotation Tags", "", "Copy");
        Check<TileMarker>("Name X Z Plane Tags", "", "Copy");
        Check<TileList<string>>("Item", "Add AddRange Insert Remove RemoveAt RemoveAll Clear Sort Reverse",
            "Contains IndexOf Find FindIndex Exists CopyTo ToArray EnsureCapacity GetEnumerator");
        Check<TilePlanes>("Item", "", "FindIndex GetEnumerator");
        Check<TileLayer<byte>>("Item", "", "Copy ToArray CopyTo GetEnumerator");
        var commands = typeof(ITileCommand).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ITileCommand).IsAssignableFrom(type))
            .Select(type => type.Name).Order(StringComparer.Ordinal);
        Assert.Equal(commands, Commands.Keys.Order(StringComparer.Ordinal));
    }

    private static void Check<T>(string setters, string writes, string nonWrites)
    {
        const BindingFlags publicMembers = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public;
        static string[] Names(string value) => value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var settable = typeof(T).GetProperties(publicMembers).Where(p => p.SetMethod?.IsPublic == true).Select(p => p.Name);
        Assert.Equal(Names(setters).Order(StringComparer.Ordinal), settable.Order(StringComparer.Ordinal));
        var methods = typeof(T).GetMethods(publicMembers).Where(m => !m.IsSpecialName).Select(m => m.Name).Distinct();
        Assert.Equal(Names(writes).Concat(Names(nonWrites)).Order(StringComparer.Ordinal), methods.Order(StringComparer.Ordinal));
    }
}
