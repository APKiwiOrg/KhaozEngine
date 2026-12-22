using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

internal static class TileOracleDependencies
{
    internal sealed record Violation(string Caller, string Target);

    internal static Violation? Check(Type? control = null, string? method = null)
    {
        using var stream = File.OpenRead(typeof(TileOracleRunner).Assembly.Location);
        using var pe = new PEReader(stream);
        var walker = new Walker(pe);
        try
        {
            if (control is null)
            {
                walker.Root(typeof(TileOracleRunner).FullName!, nameof(TileOracleRunner.Evaluate));
                walker.Root(typeof(TileOracleRunner).FullName!, nameof(TileOracleRunner.Portable));
                walker.Root(typeof(TileOracleInput).FullName!, null);
                walker.Root(typeof(PublicationOracle).FullName!, null);
                walker.Root(typeof(ResidencyOracle).FullName!, null);
                walker.Root(typeof(IdentityOracle).FullName!, null);
                walker.Root(typeof(LiveOracle).FullName!, null);
                walker.Root(typeof(CoordinatesOracle).FullName!, null);
                walker.Root(typeof(LatticeOracle).FullName!, null);
                walker.Root(typeof(CellsOracle).FullName!, null);
                walker.Root(typeof(MeshOracle).FullName!, null);
                walker.Root(typeof(DrawnOracle).FullName!, null);
                walker.Root(typeof(GroundRayOracle).FullName!, null);
                walker.Root(typeof(MapOracle).FullName!, null);
                walker.Root(typeof(MovementOracle).FullName!, null);
                walker.Root(typeof(BakeOracle).FullName!, null);
                walker.Root(typeof(PathOracle).FullName!, null);
                walker.Root(typeof(TileOutcomeRows).FullName!, null);
                walker.Root(typeof(ManifestOracle.Header).FullName!, null);
                walker.Root(typeof(ManifestOracle.Region).FullName!, null);
                walker.Root(typeof(ManifestOracle.Marker).FullName!, null);
                foreach (Type dto in CatalogDtos) walker.Root(dto.FullName!, null);
                foreach (Type dto in RegionDtos) walker.Root(dto.FullName!, null);
                foreach (Type dto in MetadataDtos) walker.Root(dto.FullName!, null);
            }
            else
            {
                walker.Root(control.FullName!, method);
            }
            return null;
        }
        catch (ForbiddenAccess failure)
        {
            return failure.Violation;
        }
    }

    private sealed class ForbiddenAccess(string caller, string target) : Exception
    {
        internal Violation Violation { get; } = new(caller, target);
    }

    private sealed class Walker(PEReader pe)
    {
        private static readonly Dictionary<short, OpCode> Opcodes = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(opcode => opcode.Value);

        private readonly MetadataReader _metadata = pe.GetMetadataReader();
        private readonly SignatureTypes _types = new();
        private readonly HashSet<MethodDefinitionHandle> _visited = [];
        private readonly HashSet<string> _helpersOutsideOracle = new(StringComparer.Ordinal);

        internal void Root(string name, string? method)
        {
            TypeDefinitionHandle root = _metadata.TypeDefinitions.Single(handle => _types.Name(_metadata, handle).Name == name);
            MethodDefinitionHandle[] roots = _metadata.GetTypeDefinition(root).GetMethods()
                .Where(handle => method is null || _metadata.GetString(_metadata.GetMethodDefinition(handle).Name) == method)
                .ToArray();
            if (roots.Length == 0 || (method is not null && roots.Length != 1))
                throw new InvalidDataException($"Unexpected dependency root count for {name}.{method}.");

            foreach (MethodDefinitionHandle handle in roots)
                Visit(handle);
            if (method is null || name == typeof(TileOracleRunner).FullName)
            {
                if (_helpersOutsideOracle.Count != 0)
                    throw new ForbiddenAccess(name, _helpersOutsideOracle.Order(StringComparer.Ordinal).First());
            }
        }

        private void Visit(MethodDefinitionHandle handle)
        {
            if (!_visited.Add(handle))
                return;
            MethodDefinition method = _metadata.GetMethodDefinition(handle);
            TypeName owner = _types.Name(_metadata, method.GetDeclaringType());
            string caller = Member(owner, _metadata.GetString(method.Name));
            if (!Frozen(owner.Name))
                _helpersOutsideOracle.Add(caller);
            if (method.RelativeVirtualAddress == 0 || (method.Attributes & MethodAttributes.PinvokeImpl) != 0 ||
                (method.ImplAttributes & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
                throw new ForbiddenAccess(caller, "Method without a managed IL body");

            VisitInitializer(owner.Definition);
            BlobReader il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            while (il.RemainingBytes > 0)
            {
                short code = il.ReadByte();
                if (code == 0xfe) code = unchecked((short)(0xfe00 | il.ReadByte()));
                OpCode operation = Opcodes[code];
                switch (operation.OperandType)
                {
                    case OperandType.InlineMethod:
                        VisitCall(method, caller, operation, MetadataTokens.EntityHandle(il.ReadInt32()));
                        break;
                    case OperandType.InlineField:
                        VisitField(method, caller, operation, MetadataTokens.EntityHandle(il.ReadInt32()));
                        break;
                    case OperandType.InlineTok:
                        // The outcome rows compare exact exception types, which compile to type tokens.
                        if (owner.Name != typeof(TileOutcomeRows).FullName ||
                            MetadataTokens.EntityHandle(il.ReadInt32()).Kind != HandleKind.TypeReference)
                            throw new ForbiddenAccess(caller, operation.Name!);
                        break;
                    case OperandType.InlineSig:
                        throw new ForbiddenAccess(caller, operation.Name!);
                    case OperandType.InlineSwitch:
                        int entries = il.ReadInt32();
                        if (entries < 0 || entries > il.RemainingBytes / sizeof(int))
                            throw new BadImageFormatException($"Invalid switch table in {caller}.");
                        il.Offset += entries * sizeof(int);
                        break;
                    default:
                        if (operation == OpCodes.Constrained)
                        {
                            // The two JsonPointer structs compile ToString as a constrained call to Object.
                            if (owner.Name != typeof(CatalogSchemaOracle).FullName || !PointerText(ref il))
                                throw new ForbiddenAccess(caller, operation.Name!);
                            break;
                        }
                        il.Offset += OperandSize(operation.OperandType);
                        break;
                }
            }
        }

        private bool PointerText(ref BlobReader il)
        {
            TypeName receiver = _types.Name(_metadata, MetadataTokens.EntityHandle(il.ReadInt32()));
            if (receiver.Assembly != "JsonPointer.Net" ||
                receiver.Name is not ("Json.Pointer.JsonPointer" or "Json.Pointer.JsonPointerSegment") ||
                il.ReadByte() != OpCodes.Callvirt.Value) return false;
            EntityHandle token = MetadataTokens.EntityHandle(il.ReadInt32());
            if (token.Kind != HandleKind.MemberReference) return false;
            MemberReference reference = _metadata.GetMemberReference((MemberReferenceHandle)token);
            TypeName owner = _types.Name(_metadata, reference.Parent);
            return Member(owner, _metadata.GetString(reference.Name)) +
                Signature(reference.DecodeMethodSignature(_types, owner.Arguments)) ==
                "System.Runtime:System.Object::ToString()->System.String";
        }

        private void VisitInitializer(TypeDefinitionHandle type)
        {
            foreach (MethodDefinitionHandle candidate in _metadata.GetTypeDefinition(type).GetMethods())
                if (_metadata.GetString(_metadata.GetMethodDefinition(candidate).Name) == ".cctor")
                    Visit(candidate);
        }

        private void VisitCall(MethodDefinition source, string caller, OpCode operation, EntityHandle token)
        {
            if (operation == OpCodes.Jmp || operation == OpCodes.Ldvirtftn)
                throw new ForbiddenAccess(caller, operation.Name!);
            ImmutableArray<TypeName> genericArguments = [];
            if (token.Kind == HandleKind.MethodSpecification)
            {
                MethodSpecification specification = _metadata.GetMethodSpecification((MethodSpecificationHandle)token);
                genericArguments = specification.DecodeSignature(_types, default);
                token = specification.Method;
            }

            MethodDefinitionHandle local;
            if (token.Kind == HandleKind.MethodDefinition)
            {
                local = (MethodDefinitionHandle)token;
            }
            else if (token.Kind == HandleKind.MemberReference)
            {
                MemberReference reference = _metadata.GetMemberReference((MemberReferenceHandle)token);
                TypeName owner = _types.Name(_metadata, reference.Parent);
                string name = _metadata.GetString(reference.Name);
                var signature = reference.DecodeMethodSignature(_types, owner.Arguments);
                string target = Member(owner, name) + Signature(signature);
                if (owner.Definition.IsNil)
                {
                    bool allowed = AllowedStringReads.Contains(target) ||
                        (operation != OpCodes.Callvirt && AllowedCalls.Contains(target)) ||
                        (operation == OpCodes.Call && IsORecordedMathCall(source, target));
                    if (allowed && signature.GenericParameterCount == 0 && IsAllowedSignatureType(signature.ReturnType) &&
                        signature.ParameterTypes.All(IsAllowedSignatureType))
                        return;
                    string sourceType = _types.Name(_metadata, source.GetDeclaringType()).Name;
                    if (sourceType == typeof(ManifestOracle).FullName && AllowedManifestCall(target, genericArguments))
                        return;
                    if (sourceType == typeof(MetadataOracle).FullName && AllowedMetadataCall(target, genericArguments))
                        return;
                    if (sourceType == typeof(IdentityOracle).FullName && genericArguments.Length == 0 && IdentityCalls.Contains(target))
                        return;
                    if ((sourceType == typeof(IdentityOracle).FullName || sourceType == typeof(ResidencyOracle).FullName) &&
                        genericArguments.Length == 0 && Utf8HashCalls.Contains(target))
                        return;
                    if (sourceType == typeof(CoordinatesOracle).FullName && genericArguments.Length == 0 && CoordinatesCalls.Contains(target))
                        return;
                    if (sourceType == typeof(LatticeOracle).FullName && genericArguments.Length == 0 &&
                        (LatticeCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(CellsOracle).FullName && genericArguments.Length == 0 &&
                        (CellsCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(MeshOracle).FullName && genericArguments.Length == 0 &&
                        (MeshCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(DrawnOracle).FullName && genericArguments.Length == 0 &&
                        (DrawnCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(GroundRayOracle).FullName && genericArguments.Length == 0 &&
                        (GroundRayCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(MapOracle).FullName && AllowedMapCall(target, genericArguments))
                        return;
                    if ((sourceType == typeof(MovementOracle).FullName || sourceType == typeof(BakeOracle).FullName) && (genericArguments.Length == 0
                        ? MovementCalls.Contains(target) : AllowedMapCall(target, genericArguments)))
                        return;
                    if (sourceType == typeof(PathOracle).FullName && AllowedPathCall(target, genericArguments))
                        return;
                    if (sourceType == typeof(TileOutcomeRows).FullName && genericArguments.Length == 0 && OutcomeCalls.Contains(target))
                        return;
                    if (sourceType == typeof(LiveOracle).FullName && genericArguments.Length == 0 && SharedDtoCalls.Contains(target))
                        return;
                    if (sourceType == typeof(CatalogSchemaOracle).FullName && genericArguments.Length == 0 &&
                        (CatalogSchemaCalls.Contains(target) || SharedDtoCalls.Contains(target)))
                        return;
                    if (sourceType == typeof(CatalogOracle).FullName && AllowedCatalogCall(target, genericArguments))
                        return;
                    if (sourceType == typeof(RegionOracle).FullName && AllowedRegionCall(target, genericArguments))
                        return;
                    if ((CatalogDtos.Any(dto => dto.FullName == sourceType) || RegionDtos.Any(dto => dto.FullName == sourceType) || MetadataDtos.Any(dto => dto.FullName == sourceType) ||
                        sourceType == typeof(ManifestOracle.Header).FullName || sourceType == typeof(ManifestOracle.Region).FullName ||
                        sourceType == typeof(ManifestOracle.Marker).FullName) &&
                        target == "System.Runtime:System.Object::.ctor()->System.Void")
                        return;
                    throw new ForbiddenAccess(caller, target);
                }
                local = _metadata.GetTypeDefinition(owner.Definition).GetMethods().SingleOrDefault(handle =>
                {
                    MethodDefinition candidate = _metadata.GetMethodDefinition(handle);
                    var definition = candidate.DecodeSignature(_types, owner.Arguments);
                    return _metadata.GetString(candidate.Name) == name && definition.Header == signature.Header &&
                        Signature(definition, qualify: true) == Signature(signature, qualify: true);
                });
                if (local.IsNil)
                    throw new ForbiddenAccess(caller, target);
            }
            else
            {
                throw new ForbiddenAccess(caller, $"Unresolved method token {token.Kind}");
            }

            MethodDefinition method = _metadata.GetMethodDefinition(local);
            TypeDefinition ownerDefinition = _metadata.GetTypeDefinition(method.GetDeclaringType());
            if (operation == OpCodes.Callvirt && (method.Attributes & MethodAttributes.Virtual) != 0 &&
                (method.Attributes & MethodAttributes.Final) == 0 && (ownerDefinition.Attributes & TypeAttributes.Sealed) == 0)
                throw new ForbiddenAccess(caller, $"Virtual dispatch to {_metadata.GetString(method.Name)}");
            Visit(local);
        }

        private bool IsORecordedMathCall(MethodDefinition source, string target)
        {
            const string unarySingle = "(System.Single)->System.Single";
            TypeName owner = _types.Name(_metadata, source.GetDeclaringType());
            string name = _metadata.GetString(source.Name);
            return owner.Name == typeof(TileOracleMath).FullName && (name is nameof(TileOracleMath.Sin) or nameof(TileOracleMath.Cos)) &&
                target == $"KhaozEngine.Native:KhaozEngine.Native.PortableMath::{name}{unarySingle}" &&
                Signature(source.DecodeSignature(_types, default)) == unarySingle;
        }

        private void VisitField(MethodDefinition method, string caller, OpCode operation, EntityHandle token)
        {
            if (token.Kind == HandleKind.FieldDefinition)
            {
                FieldDefinition field = _metadata.GetFieldDefinition((FieldDefinitionHandle)token);
                TypeName owner = _types.Name(_metadata, field.GetDeclaringType());
                string target = Member(owner, _metadata.GetString(field.Name));
                bool immutableStatic = (field.Attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) != 0;
                bool initializes = method.GetDeclaringType() == owner.Definition && _metadata.GetString(method.Name) == ".cctor";
                if (!Frozen(owner.Name) || operation == OpCodes.Ldsflda ||
                    ((field.Attributes & FieldAttributes.Static) != 0 && !immutableStatic) ||
                    (operation == OpCodes.Stsfld && !initializes))
                    throw new ForbiddenAccess(caller, target);
                VisitInitializer(owner.Definition);
                return;
            }
            if (token.Kind == HandleKind.MemberReference)
            {
                MemberReference reference = _metadata.GetMemberReference((MemberReferenceHandle)token);
                TypeName owner = _types.Name(_metadata, reference.Parent);
                string name = _metadata.GetString(reference.Name);
                TypeName signature = reference.DecodeFieldSignature(_types, owner.Arguments);
                if (!owner.Definition.IsNil)
                {
                    FieldDefinitionHandle local = _metadata.GetTypeDefinition(owner.Definition).GetFields().SingleOrDefault(handle =>
                    {
                        FieldDefinition candidate = _metadata.GetFieldDefinition(handle);
                        return _metadata.GetString(candidate.Name) == name &&
                            candidate.DecodeSignature(_types, owner.Arguments).QualifiedSignature == signature.QualifiedSignature;
                    });
                    if (local.IsNil) throw new ForbiddenAccess(caller, Member(owner, name));
                    VisitField(method, caller, operation, local);
                    return;
                }
                string type = signature.Name;
                if (operation == OpCodes.Ldfld && type == "System.Single" && owner.Assembly == "System.Numerics.Vectors" &&
                    ((owner.Name == "System.Numerics.Matrix4x4" && name.Length == 3 && name[0] == 'M' &&
                        name[1] is >= '1' and <= '4' && name[2] is >= '1' and <= '4') ||
                        (owner.Name is "System.Numerics.Quaternion" or "System.Numerics.Vector3" && name is "X" or "Y" or "Z" or "W")))
                    return;
                throw new ForbiddenAccess(caller, $"{Member(owner, name)}:{type}");
            }
            throw new ForbiddenAccess(caller, $"Unresolved field token {token.Kind}");
        }
    }

    private static bool Frozen(string name) =>
        name.StartsWith("KhaozEngine.Tests.WorldData.Tiles.Oracle.", StringComparison.Ordinal) ||
        name == typeof(TileOracleRunner).FullName || name == typeof(TileRow).FullName;

    private static string Member(TypeName owner, string name) => $"{owner.Assembly}:{owner.Name}::{name}";

    private static bool IsAllowedSignatureType(TypeName type) => type.Assembly.Length == 0 ||
        type.Assembly == "System.Numerics.Vectors";

    private static string Signature(MethodSignature<TypeName> signature, bool qualify = false)
    {
        string Name(TypeName type) => qualify ? type.QualifiedSignature : type.Signature;
        return $"({string.Join(",", signature.ParameterTypes.Select(Name))})->{Name(signature.ReturnType)}" +
            (signature.GenericParameterCount == 0 ? "" : $"<{signature.GenericParameterCount}>");
    }

    private static int OperandSize(OperandType type) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineI or OperandType.InlineString or OperandType.InlineType
            or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        _ => throw new BadImageFormatException($"Unknown IL operand {type}."),
    };

    private static readonly HashSet<string> AllowedStringReads = new(StringComparer.Ordinal)
    {
        "System.Runtime:System.String::get_Length()->System.Int32",
        "System.Runtime:System.String::get_Chars(System.Int32)->System.Char",
    };

    private static readonly HashSet<string> AllowedCalls = new(StringComparer.Ordinal)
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

    private static readonly Type[] CatalogDtos =
    [
        typeof(CatalogOracle.Body), typeof(CatalogOracle.Material), typeof(CatalogOracle.Archetype),
        typeof(CatalogOracle.Feather), typeof(CatalogOracle.Steep), typeof(CatalogOracle.Surface), typeof(CatalogOracle.Box),
    ];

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

    private static readonly Type[] RegionDtos =
        [typeof(RegionOracle.Body), typeof(RegionOracle.Layers), typeof(RegionOracle.Placement)];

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
        : AllowedMapCall(target, arguments) || (target == "System.Runtime:System.Array::Empty()->!!0[]<1>" &&
            arguments is [{ Name: "KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle+Tile" }]);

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

    private static readonly Type[] MetadataDtos =
        [typeof(MetadataOracle.Layer), typeof(MetadataOracle.Archetype), typeof(MetadataOracle.Clearance), typeof(MetadataOracle.Rule)];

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

    private static readonly HashSet<string> SharedDtoCalls = new(StringComparer.Ordinal)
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

    private readonly record struct TypeName(string Name, string Assembly = "", TypeDefinitionHandle Definition = default,
        ImmutableArray<TypeName> Arguments = default)
    {
        internal string Signature => Arguments.IsDefaultOrEmpty ? Name
            : $"{Name}[{string.Join(",", Arguments.Select(argument => argument.Signature))}]";
        internal string QualifiedSignature => Arguments.IsDefaultOrEmpty ? $"{Assembly}:{Name}"
            : $"{Assembly}:{Name}[{string.Join(",", Arguments.Select(argument => argument.QualifiedSignature))}]";
    }

    private sealed class SignatureTypes : ISignatureTypeProvider<TypeName, ImmutableArray<TypeName>>
    {
        internal TypeName Name(MetadataReader reader, EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => GetTypeFromSpecification(reader, default, (TypeSpecificationHandle)handle, 0),
            _ => throw new BadImageFormatException($"Unresolved declaring type {handle.Kind}."),
        };

        public TypeName GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition definition = reader.GetTypeDefinition(handle);
            TypeDefinitionHandle parent = definition.GetDeclaringType();
            string name = parent.IsNil ? Qualified(reader, definition.Namespace, definition.Name)
                : Name(reader, parent).Name + "+" + reader.GetString(definition.Name);
            return new(name, reader.GetString(reader.GetAssemblyDefinition().Name), handle);
        }

        public TypeName GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference reference = reader.GetTypeReference(handle);
            if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                TypeName parent = Name(reader, reference.ResolutionScope);
                return new(parent.Name + "+" + reader.GetString(reference.Name), parent.Assembly);
            }
            if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference)
                throw new BadImageFormatException($"Unresolved type reference {reference.ResolutionScope.Kind}.");
            AssemblyReference assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope);
            return new(Qualified(reader, reference.Namespace, reference.Name), reader.GetString(assembly.Name));
        }

        public TypeName GetTypeFromSpecification(MetadataReader reader, ImmutableArray<TypeName> arguments,
            TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, arguments);
        public TypeName GetPrimitiveType(PrimitiveTypeCode code) => new($"System.{code}");
        public TypeName GetSZArrayType(TypeName type) => new(type.Signature + "[]");
        public TypeName GetArrayType(TypeName type, ArrayShape shape) => new(type.Signature + "[" + new string(',', shape.Rank - 1) + "*]");
        public TypeName GetByReferenceType(TypeName type) => new(type.Signature + "&");
        public TypeName GetPointerType(TypeName type) => new(type.Signature + "*");
        public TypeName GetPinnedType(TypeName type) => new(type.Signature + " pinned");
        public TypeName GetModifiedType(TypeName modifier, TypeName type, bool required) =>
            new($"{type.Signature} mod{(required ? "req" : "opt")}({modifier.Signature})");
        public TypeName GetGenericInstantiation(TypeName generic, ImmutableArray<TypeName> arguments) => generic with { Arguments = arguments };
        public TypeName GetGenericTypeParameter(ImmutableArray<TypeName> args, int index) => args.IsDefault ? new($"!{index}") : args[index];
        public TypeName GetGenericMethodParameter(ImmutableArray<TypeName> args, int index) => new($"!!{index}");
        public TypeName GetFunctionPointerType(MethodSignature<TypeName> signature) => new("methodptr" + Signature(signature));

        private static string Qualified(MetadataReader reader, StringHandle space, StringHandle name) =>
            space.IsNil ? reader.GetString(name) : reader.GetString(space) + "." + reader.GetString(name);
    }
}
