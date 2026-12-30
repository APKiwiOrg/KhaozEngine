using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using TypeName = KhaozEngine.Tests.WorldData.TileOracleDependencies.TypeName;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Lists the runtime calls that each frozen tile oracle may make.</summary>
internal static class TileOracleAllowedCalls
{
    internal static IEnumerable<string> Types => Oracles.Keys.Concat(Dtos.Select(dto => dto.FullName!));

    internal static bool Allows(string caller, string target, ImmutableArray<TypeName> arguments) =>
        Oracles.TryGetValue(caller, out var allows) ? allows(target, arguments)
            : target == "System.Runtime:System.Object::.ctor()->System.Void" && Dtos.Any(dto => dto.FullName == caller);

    private static readonly Type[] Dtos =
    [
        typeof(ManifestOracle.Header), typeof(ManifestOracle.Region), typeof(ManifestOracle.Marker),
        typeof(MetadataOracle.Layer), typeof(MetadataOracle.Archetype), typeof(MetadataOracle.Clearance), typeof(MetadataOracle.Rule),
        typeof(RegionOracle.Body), typeof(RegionOracle.Layers), typeof(RegionOracle.Placement),
        typeof(CatalogOracle.Body), typeof(CatalogOracle.Material), typeof(CatalogOracle.Archetype),
        typeof(CatalogOracle.Feather), typeof(CatalogOracle.Steep), typeof(CatalogOracle.Surface), typeof(CatalogOracle.Box),
    ];

    private static Func<string, ImmutableArray<TypeName>, bool> Plain(params HashSet<string>[] lists) =>
        (target, arguments) => arguments.Length == 0 && lists.Any(list => list.Contains(target));

    internal static readonly HashSet<string> StringReads = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::get_Length()->System.Int32",
        "System.Runtime:System.String::get_Chars(System.Int32)->System.Char",
    };

    internal static readonly HashSet<string> Shared = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Floor(System.Double)->System.Double",
        "System.Runtime:System.Math::Abs(System.Double)->System.Double",
        "System.Runtime:System.MathF::Abs(System.Single)->System.Single",
        "System.Runtime:System.Single::IsNaN(System.Single)->System.Boolean",
        "System.Runtime:System.Double::IsNaN(System.Double)->System.Boolean",
        "System.Runtime:System.BitConverter::SingleToUInt32Bits(System.Single)->System.UInt32",
        "System.Runtime:System.BitConverter::DoubleToUInt64Bits(System.Double)->System.UInt64",
        "System.Runtime:System.BitConverter::UInt32BitsToSingle(System.UInt32)->System.Single",
        "System.Runtime:System.InvalidOperationException::.ctor()->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector3::.ctor(System.Single,System.Single,System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector3::get_UnitY()->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Multiply(System.Numerics.Vector3,System.Single)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Quaternion::.ctor(System.Numerics.Vector3,System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Quaternion::get_Identity()->System.Numerics.Quaternion",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::CreateTranslation(System.Numerics.Vector3)->System.Numerics.Matrix4x4",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::op_Multiply(System.Numerics.Matrix4x4,System.Numerics.Matrix4x4)->System.Numerics.Matrix4x4",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::.ctor(System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single,System.Single)->System.Void",
    };

    private static readonly HashSet<string> CatalogSchemaCalls = new(StringComparer.Ordinal)
    {
        "JsonSchema.Net:Json.Schema.BuildOptions::.ctor()->System.Void",
        "JsonSchema.Net:Json.Schema.SchemaRegistry::.ctor()->System.Void",
        "JsonSchema.Net:Json.Schema.BuildOptions::set_SchemaRegistry(Json.Schema.SchemaRegistry)->System.Void",
        "JsonSchema.Net:Json.Schema.JsonSchema::FromText(System.String,Json.Schema.BuildOptions,System.Uri,System.Nullable`1[System.Text.Json.JsonDocumentOptions])->Json.Schema.JsonSchema",
        "JsonSchema.Net:Json.Schema.EvaluationOptions::.ctor()->System.Void",
        "JsonSchema.Net:Json.Schema.EvaluationOptions::set_OutputFormat(Json.Schema.OutputFormat)->System.Void",
        "JsonSchema.Net:Json.Schema.JsonSchema::Evaluate(System.Text.Json.JsonElement,Json.Schema.EvaluationOptions)->Json.Schema.EvaluationResults",
        "JsonSchema.Net:Json.Schema.EvaluationResults::get_IsValid()->System.Boolean",
        "JsonSchema.Net:Json.Schema.EvaluationResults::get_Errors()->System.Collections.Generic.Dictionary`2[System.String,System.String]",
        "JsonSchema.Net:Json.Schema.EvaluationResults::get_Details()->System.Collections.Generic.List`1[Json.Schema.EvaluationResults]",
        "JsonSchema.Net:Json.Schema.EvaluationResults::get_InstanceLocation()->Json.Pointer.JsonPointer",
        "JsonSchema.Net:Json.Schema.EvaluationResults::get_EvaluationPath()->Json.Pointer.JsonPointer",
        "JsonPointer.Net:Json.Pointer.JsonPointer::get_SegmentCount()->System.Int32",
        "JsonPointer.Net:Json.Pointer.JsonPointer::GetParent(System.Int32)->System.Nullable`1[Json.Pointer.JsonPointer]",
        "JsonPointer.Net:Json.Pointer.JsonPointer::Evaluate(System.Text.Json.JsonElement)->System.Nullable`1[System.Text.Json.JsonElement]",
        "JsonPointer.Net:Json.Pointer.JsonPointer::GetSegment(System.Int32)->Json.Pointer.JsonPointerSegment",
        "JsonPointer.Net:Json.Pointer.JsonPointerSegment::Equals(System.String)->System.Boolean",
        "System.Text.Json:System.Text.Json.JsonDocumentOptions::set_CommentHandling(System.Text.Json.JsonCommentHandling)->System.Void",
        "System.Text.Json:System.Text.Json.JsonDocumentOptions::set_AllowTrailingCommas(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.JsonDocument::Parse(System.String,System.Text.Json.JsonDocumentOptions)->System.Text.Json.JsonDocument",
        "System.Text.Json:System.Text.Json.JsonDocument::get_RootElement()->System.Text.Json.JsonElement",
        "System.Text.Json:System.Text.Json.JsonElement::get_ValueKind()->System.Text.Json.JsonValueKind",
        "System.Text.Json:System.Text.Json.JsonException::get_Path()->System.String",
        "System.Runtime:System.IDisposable::Dispose()->System.Void",
        "System.Text.Encoding.Extensions:System.Text.UTF8Encoding::.ctor(System.Boolean,System.Boolean)->System.Void",
        "System.Runtime:System.Text.Encoding::GetCharCount(System.Byte[])->System.Int32",
        "System.Runtime:System.Text.Encoding::GetString(System.Byte[])->System.String",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.UInt32",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->Json.Pointer.JsonPointer",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Text.Json.JsonElement",
        "System.Runtime:System.String::Replace(System.String,System.String,System.StringComparison)->System.String",
        "System.Runtime:System.String::op_Equality(System.String,System.String)->System.Boolean",
        "System.Collections:System.Collections.Generic.Dictionary`2::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.Dictionary`2::get_Keys()->System.Collections.Generic.Dictionary`2+KeyCollection[System.String,System.String]",
        "System.Collections:System.Collections.Generic.Dictionary`2+KeyCollection::CopyTo(System.String[],System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Contains(System.String)->System.Boolean",
        "System.Collections:System.Collections.Generic.List`1::Add(System.String)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->System.String",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->Json.Schema.EvaluationResults",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->KhaozEngine.Tests.WorldData.TileRow",
    };

    private static bool AllowedCatalogCall(string target, ImmutableArray<TypeName> arguments)
    {
        if (arguments.Length == 0)
            return CatalogCalls.Contains(target) || SharedDtoCalls.Contains(target) ||
                (target.StartsWith("System.Text.Json:", StringComparison.Ordinal) && ManifestCalls.Contains(target));
        return arguments.Length == 1 &&
            (target == "System.Runtime:System.Array::Sort(!!0[])->System.Void<1>" && arguments[0] == new TypeName("System.UInt16") ||
            target == "System.Text.Json:System.Text.Json.JsonSerializer::Deserialize(System.String,System.Text.Json.JsonSerializerOptions)->!!0<1>" &&
            arguments[0].Assembly == typeof(CatalogOracle).Assembly.GetName().Name && arguments[0].Name == typeof(CatalogOracle.Body).FullName);
    }

    private static readonly HashSet<string> CatalogCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Array::Copy(System.Array,System.Int32,System.Array,System.Int32,System.Int32)->System.Void",
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Nullable`1::.ctor(System.Boolean)->System.Void",
        "System.Runtime:System.Nullable`1::.ctor(System.UInt16)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Boolean",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.UInt16",
        "System.Runtime:System.Nullable`1::GetValueOrDefault(System.Single)->System.Single",
        "System.Runtime:System.Single::IsFinite(System.Single)->System.Boolean",
        "System.Runtime:System.String::op_Equality(System.String,System.String)->System.Boolean",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::get_Converters()->System.Collections.Generic.IList`1[System.Text.Json.Serialization.JsonConverter]",
        "System.Text.Json:System.Text.Json.Serialization.JsonStringEnumConverter::.ctor()->System.Void",
        "System.Runtime:System.Collections.Generic.ICollection`1::Add(System.Text.Json.Serialization.JsonConverter)->System.Void",
    };

    private static bool AllowedRegionCall(string target, ImmutableArray<TypeName> arguments)
    {
        if (arguments.Length == 0)
            return RegionCalls.Contains(target) || SharedDtoCalls.Contains(target) ||
                (target.StartsWith("System.Text.Json:", StringComparison.Ordinal) && ManifestCalls.Contains(target));
        return arguments.Length == 1 &&
            target == "System.Text.Json:System.Text.Json.JsonSerializer::Deserialize(System.ReadOnlySpan`1[System.Byte],System.Text.Json.JsonSerializerOptions)->!!0<1>" &&
            arguments[0].Assembly == typeof(RegionOracle).Assembly.GetName().Name &&
            (arguments[0].Name == typeof(RegionOracle.Body).FullName || arguments[0].Name == typeof(ManifestOracle.Header).FullName);
    }

    private static readonly HashSet<string> IdentityCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::Concat(System.String,System.String)->System.String",
        "System.Runtime:System.String::Concat(System.String,System.String,System.String)->System.String",
        "System.Runtime:System.String::ToLowerInvariant()->System.String",
        "System.Runtime:System.Globalization.CultureInfo::get_InvariantCulture()->System.Globalization.CultureInfo",
        "System.Runtime:System.Single::ToString(System.String,System.IFormatProvider)->System.String",
    };

    private static readonly HashSet<string> Utf8HashCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Text.Encoding::get_UTF8()->System.Text.Encoding",
        "System.Runtime:System.Text.Encoding::GetBytes(System.String)->System.Byte[]",
        "System.Security.Cryptography:System.Security.Cryptography.SHA256::HashData(System.Byte[])->System.Byte[]",
        "System.Runtime:System.Convert::ToHexStringLower(System.Byte[])->System.String",
    };

    private static readonly HashSet<string> OutcomeCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Exception::GetType()->System.Type",
        "System.Runtime:System.Type::GetTypeFromHandle(System.RuntimeTypeHandle)->System.Type",
        "System.Runtime:System.Type::op_Equality(System.Type,System.Type)->System.Boolean",
        "System.Runtime:System.ArgumentException::get_ParamName()->System.String",
        "System.Runtime:System.Runtime.ExceptionServices.ExceptionDispatchInfo::Throw(System.Exception)->System.Void",
    };

    private static readonly HashSet<string> CoordinatesCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Abs(System.Int64)->System.Int64",
        "System.Runtime:System.Int128::op_Implicit(System.Int64)->System.Int128",
        "System.Runtime:System.Int128::op_Multiply(System.Int128,System.Int128)->System.Int128",
        "System.Runtime:System.Int128::op_RightShift(System.Int128,System.Int32)->System.Int128",
        "System.Runtime:System.Int128::op_Explicit(System.Int128)->System.UInt64",
        "System.Runtime:System.UInt128::op_Implicit(System.UInt64)->System.UInt128",
        "System.Runtime:System.UInt128::op_Multiply(System.UInt128,System.UInt128)->System.UInt128",
        "System.Runtime:System.UInt128::op_Addition(System.UInt128,System.UInt128)->System.UInt128",
        "System.Runtime:System.UInt128::op_RightShift(System.UInt128,System.Int32)->System.UInt128",
        "System.Runtime:System.UInt128::op_Explicit(System.UInt128)->System.UInt64",
        "System.Runtime:System.UInt128::op_Equality(System.UInt128,System.UInt128)->System.Boolean",
        "System.Runtime:System.UInt128::op_LessThan(System.UInt128,System.UInt128)->System.Boolean",
    };

    private static readonly HashSet<string> LatticeCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.MathF::Round(System.Single)->System.Single",
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
        "System.Runtime:System.Math::Clamp(System.Int32,System.Int32,System.Int32)->System.Int32",
        "System.Runtime:System.ArgumentOutOfRangeException::.ctor(System.String)->System.Void",
    };

    private static readonly HashSet<string> LowestCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.BitConverter::UInt64BitsToDouble(System.UInt64)->System.Double",
        "System.Runtime:System.Math::Ceiling(System.Double)->System.Double",
        "System.Runtime:System.Math::Clamp(System.Int64,System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.Math::Min(System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.Math::Max(System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.Math::Min(System.Int16,System.Int16)->System.Int16",
        "System.Runtime:System.Int128::op_Implicit(System.Int64)->System.Int128",
        "System.Runtime:System.Int128::op_Multiply(System.Int128,System.Int128)->System.Int128",
        "System.Runtime:System.Int128::op_GreaterThan(System.Int128,System.Int128)->System.Boolean",
        "System.Runtime:System.ValueTuple`2::.ctor(System.Int32,System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.HashSet`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.HashSet`1::Add(System.ValueTuple`2[System.Int32,System.Int32])->System.Boolean",
        "System.Collections:System.Collections.Generic.HashSet`1::get_Count()->System.Int32",
    };

    private static readonly HashSet<string> BoxesCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Min(System.Double,System.Double)->System.Double",
        "System.Numerics.Vectors:System.Numerics.Vector3::.ctor(System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Multiply(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Transform(System.Numerics.Vector3,System.Numerics.Quaternion)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Min(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Max(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Quaternion::LengthSquared()->System.Single",
    };

    private static readonly HashSet<string> PhysicsRowsCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault(System.Single)->System.Single",
    };

    private static readonly HashSet<string> CellsCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Abs(System.Int32)->System.Int32",
        "System.Runtime:System.ArgumentOutOfRangeException::.ctor(System.String)->System.Void",
    };

    private static readonly HashSet<string> MeshCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle+Position)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.CellsOracle+Position[]",
    };

    private static readonly HashSet<string> GroundChannelCalls = new(StringComparer.Ordinal)
    {
        "System.Security.Cryptography:System.Security.Cryptography.SHA256::HashData(System.Byte[])->System.Byte[]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow[])->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[][]",
    };

    private static readonly HashSet<string> WaterChannelCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
    };

    private static readonly HashSet<string> ReachChannelCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Math::Min(System.Double,System.Double)->System.Double",
        "System.Runtime:System.Math::Max(System.Double,System.Double)->System.Double",
        "System.Runtime:System.Math::BitDecrement(System.Double)->System.Double",
        "System.Runtime:System.Math::BitIncrement(System.Double)->System.Double",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow[])->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[][]",
    };

    private static readonly HashSet<string> ObjectChannelCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::.ctor(System.Char[])->System.Void",
        "System.Runtime:System.String::Concat(System.String,System.String)->System.String",
        "System.Runtime:System.String::CompareOrdinal(System.String,System.String)->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow[])->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[][]",
    };

    private static readonly HashSet<string> CoverSampleCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.ArgumentOutOfRangeException::.ctor(System.String)->System.Void",
        "System.Runtime:System.String::Equals(System.String,System.String,System.StringComparison)->System.Boolean",
        "System.Runtime:System.Math::Abs(System.Int32)->System.Int32",
        "System.Runtime:System.Math::Min(System.Int32,System.Int32)->System.Int32",
        "System.Runtime:System.Math::Clamp(System.Single,System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
        "System.Runtime:System.MathF::Min(System.Single,System.Single)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector2::.ctor(System.Single,System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector2::Distance(System.Numerics.Vector2,System.Numerics.Vector2)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::LengthSquared()->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Normalize(System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Cross(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Subtraction(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_UnaryNegation(System.Numerics.Vector3)->System.Numerics.Vector3",
    };

    private static readonly HashSet<string> CoverCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
    };

    private static readonly HashSet<string> CoverBatchCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.ArgumentException::.ctor(System.String)->System.Void",
        "System.Runtime:System.Math::Ceiling(System.Double)->System.Double",
        "System.Runtime:System.Math::Min(System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.Math::Max(System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.Math::Clamp(System.Single,System.Single,System.Single)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::get_UnitZ()->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Cross(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Normalize(System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::CreateScale(System.Single)->System.Numerics.Matrix4x4",
        "KhaozEngine.Native:KhaozEngine.Native.PortableMath::Sin(System.Single)->System.Single",
        "KhaozEngine.Native:KhaozEngine.Native.PortableMath::Cos(System.Single)->System.Single",
        "System.Runtime:System.MathF::FusedMultiplyAdd(System.Single,System.Single,System.Single)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::get_Item(System.Int32,System.Int32)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::set_Item(System.Int32,System.Int32,System.Single)->System.Void",
    };

    private static readonly HashSet<string> CoverChannelCalls = new(StringComparer.Ordinal)
    {
        "System.Numerics.Vectors:System.Numerics.Vector3::Normalize(System.Numerics.Vector3)->System.Numerics.Vector3",
    };

    private static readonly HashSet<string> DrawnCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
        "System.Runtime:System.MathF::Min(System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Max(System.Single,System.Single)->System.Single",
        "System.Runtime:System.Math::Clamp(System.Single,System.Single,System.Single)->System.Single",
    };

    private static readonly HashSet<string> GroundRayCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
        "System.Runtime:System.Single::IsPositiveInfinity(System.Single)->System.Boolean",
        "System.Numerics.Vectors:System.Numerics.Vector3::LengthSquared()->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Normalize(System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Dot(System.Numerics.Vector3,System.Numerics.Vector3)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Cross(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Subtraction(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
    };

    private static bool AllowedMapCall(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? MapCalls.Contains(target)
        : target == "System.Runtime:System.Array::Empty()->!!0[]<1>" && arguments is [var element] &&
            element == new TypeName("System.UInt32[]");

    private static readonly HashSet<string> WalkCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault(System.Single)->System.Single",
        "System.Runtime:System.Char::ToString()->System.String",
        "System.Runtime:System.Math::Max(System.Int32,System.Int32)->System.Int32",
        "System.Runtime:System.Math::Ceiling(System.Double)->System.Double",
        "System.Runtime:System.MathF::Max(System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Sqrt(System.Single)->System.Single",
    };

    private static readonly HashSet<string> WalkQueryCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault(System.Single)->System.Single",
        "System.Runtime:System.Math::Clamp(System.Single,System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Floor(System.Single)->System.Single",
        "System.Runtime:System.Single::IsFinite(System.Single)->System.Boolean",
        "System.Runtime:System.Single::IsPositiveInfinity(System.Single)->System.Boolean",
        "System.Numerics.Vectors:System.Numerics.Vector3::LengthSquared()->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Normalize(System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
    };

    private static readonly HashSet<string> MapCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.Dictionary`2::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.Dictionary`2::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.Dictionary`2::ContainsKey(KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord)->System.Boolean",
        "System.Collections:System.Collections.Generic.Dictionary`2::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord,System.UInt16[][])->System.Void",
        "System.Collections:System.Collections.Generic.Dictionary`2::Remove(KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord)->System.Boolean",
        "System.Collections:System.Collections.Generic.Dictionary`2::TryGetValue(KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord,System.UInt16[][]&)->System.Boolean",
        "System.Collections:System.Collections.Generic.Dictionary`2::get_Keys()->System.Collections.Generic.Dictionary`2+KeyCollection[KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord,System.UInt16[][]]",
        "System.Collections:System.Collections.Generic.Dictionary`2+KeyCollection::CopyTo(KhaozEngine.Tests.WorldData.Tiles.Oracle.MapOracle+RegionCoord[],System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[]",
    };

    private static bool AllowedMovementCall(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? MovementCalls.Contains(target) : AllowedMapCall(target, arguments);

    private static readonly HashSet<string> MovementCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.Dictionary`2::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[]",
        "System.Runtime:System.ArgumentOutOfRangeException::.ctor(System.String)->System.Void",
    };

    private static bool AllowedPathCall(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? MovementCalls.Contains(target) || PathCalls.Contains(target)
        : AllowedMapCall(target, arguments) || EmptyTiles(target, arguments);

    private static bool EmptyTiles(string target, ImmutableArray<TypeName> arguments) =>
        target == "System.Runtime:System.Array::Empty()->!!0[]<1>" &&
        arguments is [{ Name: "KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle+Tile" }];

    private static bool AllowedReachCall(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? ReachCalls.Contains(target) : EmptyTiles(target, arguments);

    private static readonly HashSet<string> ReachCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.List`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle+Tile)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle+Tile",
        "System.Collections:System.Collections.Generic.HashSet`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.HashSet`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle+Tile)->System.Boolean",
        "System.Runtime:System.Math::Max(System.Int64,System.Int64)->System.Int64",
        "System.Runtime:System.ArgumentOutOfRangeException::.ctor(System.String)->System.Void",
    };

    private static bool AllowedPathWireCall(string target, ImmutableArray<TypeName> arguments) => arguments.Length == 0
        ? PathWireCalls.Contains(target) : AllowedMapCall(target, arguments) || EmptyTiles(target, arguments);

    private static readonly HashSet<string> PathWireCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.Dictionary`2::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[]",
    };

    private static readonly HashSet<string> PathCalls = new(StringComparer.Ordinal)
    {
        "System.Collections:System.Collections.Generic.Queue`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.Queue`1::Enqueue(System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.Queue`1::Dequeue()->System.Int32",
        "System.Collections:System.Collections.Generic.Queue`1::get_Count()->System.Int32",
        "System.Runtime:System.Math::Abs(System.Int64)->System.Int64",
        "System.Runtime:System.UInt128::get_MaxValue()->System.UInt128",
        "System.Runtime:System.UInt128::op_Implicit(System.UInt64)->System.UInt128",
        "System.Runtime:System.UInt128::op_Multiply(System.UInt128,System.UInt128)->System.UInt128",
        "System.Runtime:System.UInt128::op_Addition(System.UInt128,System.UInt128)->System.UInt128",
        "System.Runtime:System.UInt128::op_LessThan(System.UInt128,System.UInt128)->System.Boolean",
        "System.Runtime:System.UInt128::op_Equality(System.UInt128,System.UInt128)->System.Boolean",
    };

    private static readonly HashSet<string> WaterMaskCalls = new(StringComparer.Ordinal)
    {
        ":System.Boolean[,*]::.ctor(System.Int32,System.Int32)->System.Void",
        ":System.Boolean[,*]::Get(System.Int32,System.Int32)->System.Boolean",
        ":System.Boolean[,*]::Set(System.Int32,System.Int32,System.Boolean)->System.Void",
        "System.Runtime:System.Array::GetLength(System.Int32)->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::Clear()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::RemoveAt(System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Cell)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Cell",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect",
        "System.Collections:System.Collections.Generic.List`1::set_Item(System.Int32,KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect[]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect[])->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Rect[][]",
        "System.Collections:System.Collections.Generic.Stack`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.Stack`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.Stack`1::Clear()->System.Void",
        "System.Collections:System.Collections.Generic.Stack`1::Push(KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Cell)->System.Void",
        "System.Collections:System.Collections.Generic.Stack`1::Pop()->KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterMaskOracle+Cell",
    };

    private static readonly HashSet<string> WaterCalls = new(StringComparer.Ordinal)
    {
        ":System.Boolean[,*]::.ctor(System.Int32,System.Int32)->System.Void",
        ":System.Boolean[,*]::Set(System.Int32,System.Int32,System.Boolean)->System.Void",
        "System.Runtime:System.Math::Max(System.Int32,System.Int32)->System.Int32",
    };

    private static readonly HashSet<string> GeometryCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Ceiling(System.Double)->System.Double",
        "System.Runtime:System.Math::Max(System.Int32,System.Int32)->System.Int32",
        "System.Runtime:System.Single::IsFinite(System.Single)->System.Boolean",
        "System.Numerics.Vectors:System.Numerics.Vector3::.ctor(System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector3::Min(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Max(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Distance(System.Numerics.Vector3,System.Numerics.Vector3)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Cross(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::Length()->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Addition(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector3::op_Subtraction(System.Numerics.Vector3,System.Numerics.Vector3)->System.Numerics.Vector3",
        "System.Collections:System.Collections.Generic.List`1::Add(System.Numerics.Vector3)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->System.Numerics.Vector3[]",
    };

    private static readonly HashSet<string> SolidCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Math::Ceiling(System.Double)->System.Double",
        "System.Runtime:System.Math::Max(System.Double,System.Double)->System.Double",
        "System.Runtime:System.Math::Clamp(System.Double,System.Double,System.Double)->System.Double",
        "System.Runtime:System.MathF::Min(System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Max(System.Single,System.Single)->System.Single",
        "System.Runtime:System.MathF::Sqrt(System.Single)->System.Single",
        "System.Runtime:System.Single::IsNegativeInfinity(System.Single)->System.Boolean",
        "System.Runtime:System.Nullable`1::.ctor(System.Int64)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Int64",
    };

    private static readonly HashSet<string> ProbeCalls = new(StringComparer.Ordinal)
    {
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::Invert(System.Numerics.Matrix4x4,System.Numerics.Matrix4x4&)->System.Boolean",
        "System.Numerics.Vectors:System.Numerics.Matrix4x4::get_Item(System.Int32,System.Int32)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector3::Transform(System.Numerics.Vector3,System.Numerics.Matrix4x4)->System.Numerics.Vector3",
        "System.Numerics.Vectors:System.Numerics.Vector2::.ctor(System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector2::.ctor(System.Single,System.Single)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector2::get_Item(System.Int32)->System.Single",
        "System.Numerics.Vectors:System.Numerics.Vector2::Min(System.Numerics.Vector2,System.Numerics.Vector2)->System.Numerics.Vector2",
        "System.Numerics.Vectors:System.Numerics.Vector2::Max(System.Numerics.Vector2,System.Numerics.Vector2)->System.Numerics.Vector2",
        "System.Runtime:System.Nullable`1::.ctor(KhaozEngine.Tests.WorldData.Tiles.Oracle.ProbeOracle+Penetration)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->KhaozEngine.Tests.WorldData.Tiles.Oracle.ProbeOracle+Penetration",
    };

    private static readonly HashSet<string> PlanCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::.ctor(System.Char[])->System.Void",
        "System.Runtime:System.String::op_Equality(System.String,System.String)->System.Boolean",
        "System.Runtime:System.String::op_Inequality(System.String,System.String)->System.Boolean",
        "System.Runtime:System.String::CompareOrdinal(System.String,System.String)->System.Int32",
    };

    private static readonly HashSet<string> ClearanceRulesCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.Int64::CompareTo(System.Int64)->System.Int32",
        "System.Runtime:System.Math::Clamp(System.Double,System.Double,System.Double)->System.Double",
        "System.Runtime:System.String::op_Inequality(System.String,System.String)->System.Boolean",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Int64",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->KhaozEngine.Tests.WorldData.Tiles.Oracle.ProbeOracle+Penetration",
        "System.Runtime:System.ValueTuple`2::.ctor(System.Int64,System.Int64)->System.Void",
        "System.Runtime:System.Comparison`1::.ctor(System.Object,System.IntPtr)->System.Void",
        "System.Numerics.Vectors:System.Numerics.Vector2::get_Item(System.Int32)->System.Single",
        "System.Collections:System.Collections.Generic.List`1::Add(System.Int32)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Clear()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Sort()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Sort(System.Comparison`1[System.Int32])->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->System.Int32[]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.ClearanceRulesOracle+Listed)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.ClearanceRulesOracle+Listed[]",
        "System.Collections:System.Collections.Generic.Dictionary`2::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.Dictionary`2::Add(System.ValueTuple`2[System.Int64,System.Int64],System.Collections.Generic.List`1[System.Int32])->System.Void",
        "System.Collections:System.Collections.Generic.Dictionary`2::TryGetValue(System.ValueTuple`2[System.Int64,System.Int64],System.Collections.Generic.List`1[System.Int32]&)->System.Boolean",
    };

    private static readonly HashSet<string> ClearanceCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::.ctor(System.Char[])->System.Void",
        "System.Runtime:System.String::op_Equality(System.String,System.String)->System.Boolean",
        "System.Runtime:System.String::op_Inequality(System.String,System.String)->System.Boolean",
    };

    private static readonly HashSet<string> RegionCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.ReadOnlySpan`1::.ctor(System.Byte[],System.Int32,System.Int32)->System.Void",
        "System.Security.Cryptography:System.Security.Cryptography.SHA256::HashData(System.ReadOnlySpan`1[System.Byte])->System.Byte[]",
        "System.Runtime:System.Convert::ToHexStringLower(System.Byte[])->System.String",
        "System.Runtime:System.Convert::FromBase64String(System.String)->System.Byte[]",
        "System.Runtime:System.String::Equals(System.String,System.String,System.StringComparison)->System.Boolean",
        "System.Runtime:System.Nullable`1::.ctor(System.Int64)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Int64",
    };

    private static bool AllowedMetadataCall(string target, ImmutableArray<TypeName> arguments)
    {
        if (arguments.Length == 0)
            return MetadataCalls.Contains(target) || SharedDtoCalls.Contains(target);
        if (arguments.Length != 1) return false;
        return target switch
        {
            "System.Runtime:System.Array::Empty()->!!0[]<1>" =>
                arguments[0].Name == typeof(TileRow).FullName && arguments[0].Assembly == typeof(TileRow).Assembly.GetName().Name,
            "System.Runtime:System.Array::Sort(!!0[])->System.Void<1>" => arguments[0] == new TypeName("System.UInt16"),
            _ => false,
        };
    }

    private static readonly HashSet<string> MetadataCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.StringComparer::get_Ordinal()->System.StringComparer",
        "System.Collections:System.Collections.Generic.HashSet`1::.ctor(System.Collections.Generic.IEqualityComparer`1[System.String])->System.Void",
        "System.Collections:System.Collections.Generic.HashSet`1::Add(System.String)->System.Boolean",
        "System.Runtime:System.Single::IsFinite(System.Single)->System.Boolean",
        "System.Runtime:System.String::op_Inequality(System.String,System.String)->System.Boolean",
        "System.Runtime:System.String::StartsWith(System.Char)->System.Boolean",
        "System.Runtime:System.String::Contains(System.Char)->System.Boolean",
        "System.Runtime:System.Char::IsAsciiLetter(System.Char)->System.Boolean",
        "System.Runtime:System.Nullable`1::GetValueOrDefault(System.Single)->System.Single",
        "System.Collections:System.Collections.Generic.List`1::get_Count()->System.Int32",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->System.UInt16",
        "System.Collections:System.Collections.Generic.List`1::Add(System.UInt16)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->System.UInt16[]",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.Tiles.Oracle.ManifestOracle+Marker)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::get_Item(System.Int32)->KhaozEngine.Tests.WorldData.Tiles.Oracle.ManifestOracle+Marker",
        "System.Collections:System.Collections.Generic.List`1::set_Item(System.Int32,KhaozEngine.Tests.WorldData.Tiles.Oracle.ManifestOracle+Marker)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.Tiles.Oracle.ManifestOracle+Marker[]",
    };

    private static bool AllowedManifestCall(string target, ImmutableArray<TypeName> arguments)
    {
        if (arguments.Length == 0)
            return ManifestCalls.Contains(target) || SharedDtoCalls.Contains(target);
        if (arguments.Length != 1)
            return false;
        return target switch
        {
            "System.Text.Json:System.Text.Json.Nodes.JsonValue::TryGetValue(!!0&)->System.Boolean<1>" =>
                arguments[0] == new TypeName("System.Int32"),
            "System.Text.Json:System.Text.Json.JsonSerializer::Deserialize(System.Text.Json.Nodes.JsonNode,System.Text.Json.JsonSerializerOptions)->!!0<1>" =>
                arguments[0].Assembly == typeof(ManifestOracle).Assembly.GetName().Name &&
                arguments[0].Name == typeof(ManifestOracle.Header).FullName,
            _ => false,
        };
    }

    internal static readonly HashSet<string> SharedDtoCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::IsNullOrWhiteSpace(System.String)->System.Boolean",
        "System.Runtime:System.Nullable`1::.ctor(System.Int32)->System.Void",
        "System.Runtime:System.Nullable`1::.ctor(System.UInt32)->System.Void",
        "System.Runtime:System.Nullable`1::get_HasValue()->System.Boolean",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Int32",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.Single",
        "System.Collections:System.Collections.Generic.List`1::.ctor()->System.Void",
        "System.Collections:System.Collections.Generic.List`1::Add(KhaozEngine.Tests.WorldData.TileRow)->System.Void",
        "System.Collections:System.Collections.Generic.List`1::ToArray()->KhaozEngine.Tests.WorldData.TileRow[]",
    };

    private static readonly HashSet<string> ManifestCalls = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.IO.MemoryStream::.ctor(System.Byte[],System.Int32,System.Int32,System.Boolean)->System.Void",
        "System.Runtime:System.IO.StreamReader::.ctor(System.IO.Stream,System.Text.Encoding,System.Boolean)->System.Void",
        "System.Runtime:System.IO.TextReader::ReadToEnd()->System.String",
        "System.Runtime:System.IDisposable::Dispose()->System.Void",
        "System.Runtime:System.Text.Encoding::get_UTF8()->System.Text.Encoding",
        "System.Runtime:System.Nullable`1::.ctor(System.Single)->System.Void",
        "System.Runtime:System.Nullable`1::GetValueOrDefault()->System.UInt32",
        "System.Runtime:System.Nullable`1::.ctor(System.Text.Json.Nodes.JsonNodeOptions)->System.Void",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::Parse(System.String,System.Nullable`1[System.Text.Json.Nodes.JsonNodeOptions],System.Text.Json.JsonDocumentOptions)->System.Text.Json.Nodes.JsonNode",
        "System.Text.Json:System.Text.Json.Nodes.JsonNodeOptions::set_PropertyNameCaseInsensitive(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.JsonDocumentOptions::set_CommentHandling(System.Text.Json.JsonCommentHandling)->System.Void",
        "System.Text.Json:System.Text.Json.JsonDocumentOptions::set_AllowTrailingCommas(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::get_Item(System.String)->System.Text.Json.Nodes.JsonNode",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::set_Item(System.String,System.Text.Json.Nodes.JsonNode)->System.Void",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::op_Implicit(System.Int32)->System.Text.Json.Nodes.JsonNode",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::op_Implicit(System.String)->System.Text.Json.Nodes.JsonNode",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::op_Explicit(System.Text.Json.Nodes.JsonNode)->System.Int32",
        "System.Text.Json:System.Text.Json.Nodes.JsonObject::.ctor(System.Nullable`1[System.Text.Json.Nodes.JsonNodeOptions])->System.Void",
        "System.Text.Json:System.Text.Json.JsonException::get_Path()->System.String",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::.ctor()->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_PropertyNameCaseInsensitive(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.JsonNamingPolicy::get_CamelCase()->System.Text.Json.JsonNamingPolicy",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_PropertyNamingPolicy(System.Text.Json.JsonNamingPolicy)->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_ReadCommentHandling(System.Text.Json.JsonCommentHandling)->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_AllowTrailingCommas(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_WriteIndented(System.Boolean)->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_NewLine(System.String)->System.Void",
        "System.Text.Json:System.Text.Json.JsonSerializerOptions::set_DefaultIgnoreCondition(System.Text.Json.Serialization.JsonIgnoreCondition)->System.Void",
        "System.Text.Json:System.Text.Json.Nodes.JsonNode::ToJsonString(System.Text.Json.JsonSerializerOptions)->System.String",
    };

    private static readonly Dictionary<string, Func<string, ImmutableArray<TypeName>, bool>> Oracles = new(StringComparer.Ordinal)
    {
        [typeof(ManifestOracle).FullName!] = AllowedManifestCall,
        [typeof(MetadataOracle).FullName!] = AllowedMetadataCall,
        [typeof(RegionOracle).FullName!] = AllowedRegionCall,
        [typeof(CatalogSchemaOracle).FullName!] = Plain(CatalogSchemaCalls, SharedDtoCalls),
        [typeof(CatalogOracle).FullName!] = AllowedCatalogCall,
        [typeof(IdentityOracle).FullName!] = Plain(IdentityCalls, Utf8HashCalls),
        [typeof(ResidencyOracle).FullName!] = Plain(Utf8HashCalls),
        [typeof(TileOutcomeRows).FullName!] = Plain(OutcomeCalls),
        [typeof(CoordinatesOracle).FullName!] = Plain(CoordinatesCalls),
        [typeof(LatticeOracle).FullName!] = Plain(LatticeCalls, SharedDtoCalls),
        [typeof(CellsOracle).FullName!] = Plain(CellsCalls, SharedDtoCalls),
        [typeof(MeshOracle).FullName!] = Plain(MeshCalls, SharedDtoCalls),
        [typeof(DrawnOracle).FullName!] = Plain(DrawnCalls, SharedDtoCalls),
        [typeof(GroundRayOracle).FullName!] = Plain(GroundRayCalls, SharedDtoCalls),
        [typeof(MapOracle).FullName!] = AllowedMapCall,
        [typeof(MovementOracle).FullName!] = AllowedMovementCall,
        [typeof(BakeOracle).FullName!] = AllowedMovementCall,
        [typeof(RebakeOracle).FullName!] = AllowedMovementCall,
        [typeof(PathOracle).FullName!] = AllowedPathCall,
        [typeof(PathWireOracle).FullName!] = AllowedPathWireCall,
        [typeof(ReachOracle).FullName!] = AllowedReachCall,
        [typeof(PlacementOracle).FullName!] = Plain(SharedDtoCalls),
        [typeof(WalkRowsOracle).FullName!] = Plain(WalkCalls, SharedDtoCalls),
        [typeof(WalkOracle).FullName!] = Plain(WalkQueryCalls, SharedDtoCalls),
        [typeof(LowestOracle).FullName!] = Plain(LowestCalls, SharedDtoCalls),
        [typeof(BoxesOracle).FullName!] = Plain(BoxesCalls, SharedDtoCalls),
        [typeof(PhysicsRowsOracle).FullName!] = Plain(PhysicsRowsCalls, SharedDtoCalls),
        [typeof(WaterMaskOracle).FullName!] = Plain(WaterMaskCalls, SharedDtoCalls),
        [typeof(WaterOracle).FullName!] = Plain(WaterCalls, SharedDtoCalls),
        [typeof(GeometryOracle).FullName!] = Plain(GeometryCalls, SharedDtoCalls),
        [typeof(SolidOracle).FullName!] = Plain(SolidCalls, SharedDtoCalls),
        [typeof(ProbeOracle).FullName!] = Plain(ProbeCalls, SharedDtoCalls),
        [typeof(PlanOracle).FullName!] = Plain(PlanCalls, SharedDtoCalls),
        [typeof(ClearanceRulesOracle).FullName!] = Plain(ClearanceRulesCalls, SharedDtoCalls),
        [typeof(ClearanceOracle).FullName!] = Plain(ClearanceCalls, SharedDtoCalls),
        [typeof(GroundChannelOracle).FullName!] = Plain(GroundChannelCalls, SharedDtoCalls),
        [typeof(WaterChannelOracle).FullName!] = Plain(WaterChannelCalls, SharedDtoCalls),
        [typeof(ReachChannelOracle).FullName!] = Plain(ReachChannelCalls, SharedDtoCalls),
        [typeof(ObjectChannelOracle).FullName!] = Plain(ObjectChannelCalls, SharedDtoCalls, StringReads),
        [typeof(CoverSampleOracle).FullName!] = Plain(CoverSampleCalls),
        [typeof(CoverOracle).FullName!] = Plain(CoverCalls, SharedDtoCalls),
        [typeof(CoverBatchOracle).FullName!] = Plain(CoverBatchCalls),
        [typeof(CoverChannelOracle).FullName!] = Plain(CoverChannelCalls, SharedDtoCalls),
        [typeof(InteriorFillOracle).FullName!] = TileInteriorOracleCalls.AllowsFill,
        [typeof(InteriorOracle).FullName!] = TileInteriorOracleCalls.AllowsCollect,
        [typeof(InteriorOracle.Meshes).FullName!] = TileInteriorOracleCalls.AllowsMeshes,
    };
}
