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
                foreach (string type in TileOracleAllowedCalls.Types) walker.Root(type, null);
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
                    bool allowed = TileOracleAllowedCalls.StringReads.Contains(target) ||
                        (operation != OpCodes.Callvirt && TileOracleAllowedCalls.Shared.Contains(target)) ||
                        (operation == OpCodes.Call && IsORecordedMathCall(source, target));
                    if (allowed && signature.GenericParameterCount == 0 && IsAllowedSignatureType(signature.ReturnType) &&
                        signature.ParameterTypes.All(IsAllowedSignatureType))
                        return;
                    string sourceType = _types.Name(_metadata, source.GetDeclaringType()).Name;
                    if (TileOracleAllowedCalls.Allows(sourceType, target, genericArguments))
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
            TypeName called = _types.Name(_metadata, method.GetDeclaringType());
            // The text of the collector is pinned, so a call to it is checked like one into another assembly and not followed.
            if (called.Name == typeof(TileWorldInteriors).FullName)
            {
                string target = Member(called, _metadata.GetString(method.Name)) + Signature(method.DecodeSignature(_types, default));
                if (!TileOracleAllowedCalls.Allows(_types.Name(_metadata, source.GetDeclaringType()).Name, target, genericArguments))
                    throw new ForbiddenAccess(caller, target);
                return;
            }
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
                        (owner.Name is "System.Numerics.Quaternion" or "System.Numerics.Vector3" or "System.Numerics.Vector2" && name is "X" or "Y" or "Z" or "W")))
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

    internal readonly record struct TypeName(string Name, string Assembly = "", TypeDefinitionHandle Definition = default,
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
