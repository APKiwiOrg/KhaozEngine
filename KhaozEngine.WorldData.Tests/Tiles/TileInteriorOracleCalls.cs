using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using TypeName = KhaozEngine.Tests.WorldData.TileOracleDependencies.TypeName;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Lists the runtime calls of the interior oracle. It is the only one that may call live TileWorld code, because the generator checks that the collector is the one of O, or the reviewed one where layers moved to native memory.</summary>
internal static class TileInteriorOracleCalls
{
    internal static bool AllowsFill(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0 && FillCalls.Contains(target);

    internal static bool AllowsMeshes(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0 && MeshCalls.Contains(target);

    /// <summary>An empty list of arguments compiles to an empty array.</summary>
    internal static bool AllowsCollect(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? CollectCalls.Contains(target) || TileOracleAllowedCalls.SharedDtoCalls.Contains(target)
        : target == "System.Runtime:System.Array::Empty()->!!0[]<1>";

    private static readonly HashSet<string> FillCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.HashSet`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.Queue`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.HashSet`1::Add(System.Int64)->System.Boolean",
        "System.Collections:System.Collections.Generic.Queue`1::Enqueue(System.Int64)->System.Void",
        "System.Collections:System.Collections.Generic.Queue`1::Dequeue()->System.Int64",
        "System.Collections:System.Collections.Generic.HashSet`1::Contains(System.Int64)->System.Boolean",
        "System.Collections:System.Collections.Generic.HashSet`1::get_Count()->System.Int32",
        "System.Runtime:System.Math::Min(System.Int32,System.Int32)->System.Int32",
        "System.Runtime:System.Math::Max(System.Int32,System.Int32)->System.Int32",
        "System.Collections:System.Collections.Generic.Queue`1::get_Count()->System.Int32",
    };

    private static readonly HashSet<string> MeshCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Object::.ctor()->System.Void",
        "System.Runtime:System.String::op_Equality(System.String,System.String)->System.Boolean",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.ClearanceMesh::.ctor(System.Collections.Generic.IReadOnlyList`1[System.Numerics.Vector3],System.Collections.Generic.IReadOnlyList`1[System.Int32])->System.Void",
    };

    private static readonly HashSet<string> CollectCalls = new(StringComparer.Ordinal)
    {
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::.ctor()->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::set_PlaneCount(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::set_PlaneHeight(System.Single)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::set_TileSize(System.Single)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.RegionCoord::.ctor(System.Int32,System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldDocument::GetOrCreateRegion(KhaozEngine.TileWorld.RegionCoord)->KhaozEngine.TileWorld.TileRegion",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileRegion::Plane(System.Int32)->KhaozEngine.TileWorld.TilePlaneData",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TilePlaneData::set_Heights(KhaozEngine.TileWorld.TileLayer`1[System.Int16])->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TilePlaneData::set_Settings(KhaozEngine.TileWorld.TileLayer`1[System.Byte])->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileLayer`1::.ctor(System.ReadOnlySpan`1[System.Int16])->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileLayer`1::.ctor(System.ReadOnlySpan`1[System.Byte])->System.Void",
        "System.Runtime:System.ReadOnlySpan`1::op_Implicit(System.Int16[])->System.ReadOnlySpan`1[System.Int16]",
        "System.Runtime:System.ReadOnlySpan`1::op_Implicit(System.Byte[])->System.ReadOnlySpan`1[System.Byte]",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileRegion::get_Objects()->KhaozEngine.TileWorld.TileList`1[KhaozEngine.TileWorld.TileObject]",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::.ctor()->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_Id(System.Int64)->System.Void",
        "System.Runtime:System.String::.ctor(System.Char[])->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_ArchetypeId(System.String)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_X(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_Z(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_Plane(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObject::set_Rotation(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileList`1::Add(KhaozEngine.TileWorld.TileObject)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::.ctor()->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_SizeX(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_SizeZ(System.Int32)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_YawOffsetDegrees(System.Single)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_IsRoof(System.Boolean)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_CollisionKind(KhaozEngine.TileWorld.TileCollisionKind)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_Id(System.String)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileObjectArchetype::set_MeshRef(System.String)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileCatalogRows+Archetype::.ctor(System.String,System.String,System.Boolean,KhaozEngine.TileWorld.TileObjectArchetype)->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileCatalogRows::.ctor(KhaozEngine.TileWorld.TileCatalogRows+Material[],KhaozEngine.TileWorld.TileCatalogRows+Archetype[])->System.Void",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldCatalogs::FromRows(KhaozEngine.TileWorld.TileCatalogRows)->KhaozEngine.TileWorld.TileWorldCatalogs",
        "KhaozEngine.WorldData.Tests:KhaozEngine.Tests.WorldData.Tiles.Oracle.TileWorldInteriors::.ctor(KhaozEngine.TileWorld.TileWorldDocument,KhaozEngine.TileWorld.TileWorldCatalogs,KhaozEngine.TileWorld.ITileMeshGeometry)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector2::.ctor(System.Single,System.Single)->System.Void",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorWindow::.ctor(System.Numerics.Vector2,System.Single,System.Int32)->System.Void",
        "KhaozEngine.WorldData.Tests:KhaozEngine.Tests.WorldData.Tiles.Oracle.TileWorldInteriors::CellSizeFor(System.Single)->System.Single",
        "KhaozEngine.WorldData.Tests:KhaozEngine.Tests.WorldData.Tiles.Oracle.TileWorldInteriors::Collect(KhaozEngine.Primitives.InteriorWindow)->KhaozEngine.Primitives.InteriorSourceResult",
        "KhaozEngine.WorldData.Tests:KhaozEngine.Tests.WorldData.Tiles.Oracle.TileWorldInteriors::get_LastIssues()->System.Collections.Generic.IReadOnlyList`1[KhaozEngine.TileWorld.TileWorldIssue]",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorSourceResult::get_Volumes()->System.Collections.Generic.IReadOnlyList`1[KhaozEngine.Primitives.InteriorVolume]",
        "System.Runtime:System.Collections.Generic.IReadOnlyCollection`1::get_Count()->System.Int32",
        "System.Runtime:System.Collections.Generic.IReadOnlyList`1::get_Item(System.Int32)->KhaozEngine.Primitives.InteriorVolume",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorVolume::get_Outline()->System.Collections.Generic.IReadOnlyList`1[System.Numerics.Vector2]",
        "System.Runtime:System.Collections.Generic.IReadOnlyList`1::get_Item(System.Int32)->System.Numerics.Vector2",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorVolume::get_FloorY()->System.Single",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorVolume::get_CeilingY()->System.Single",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorVolume::get_Roofs()->System.Collections.Generic.IReadOnlyList`1[KhaozEngine.Primitives.InteriorRoof]",
        "System.Runtime:System.Collections.Generic.IReadOnlyList`1::get_Item(System.Int32)->KhaozEngine.Primitives.InteriorRoof",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorRoof::get_LocalToWorld()->System.Numerics.Matrix4x4",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorRoof::get_Samples()->KhaozEngine.Primitives.ClearanceSamples",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.ClearanceSamples::get_Points()->System.Collections.Generic.IReadOnlyList`1[System.Numerics.Vector3]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow[])->System.Void",
        "System.Runtime:System.Collections.Generic.IReadOnlyList`1::get_Item(System.Int32)->KhaozEngine.TileWorld.TileWorldIssue",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldIssue::get_Tile()->System.Nullable`1[KhaozEngine.TileWorld.TileCoord]",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldIssue::get_Message()->System.String",
        "System.Runtime:System.String::IndexOf(System.String,System.StringComparison)->System.Int32",
        "System.Runtime:System.String::Substring(System.Int32,System.Int32)->System.String",
        "System.Runtime:System.Globalization.CultureInfo::get_InvariantCulture()->System.Globalization.CultureInfo",
        "System.Runtime:System.Int64::Parse(System.String,System.IFormatProvider)->System.Int64",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->KhaozEngine.TileWorld.TileCoord",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileWorldIssue::get_Code()->System.String",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileCoord::get_X()->System.Int32",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileCoord::get_Z()->System.Int32",
        "KhaozEngine.TileWorld:KhaozEngine.TileWorld.TileCoord::get_Plane()->System.Int32",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorSourceResult::get_Encoding()->KhaozEngine.Primitives.InteriorEncoding",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorEncoding::get_BaseY()->System.Single",
        "KhaozEngine.Primitives:KhaozEngine.Primitives.InteriorEncoding::get_StepY()->System.Single",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[][]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle+Channel)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle+Channel[]",
    };
}
