using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal static class VertexInputFormats
{
    private const uint Vertex = 0, Input = 1, BuiltIn = 11, Location = 30;
    private const ushort OpName = 5, OpEntryPoint = 15, OpTypeFloat = 22, OpTypeVector = 23,
        OpTypePointer = 32, OpVariable = 59, OpDecorate = 71;

    internal static void RequireSpirv(ReadOnlySpan<byte> code, string programId, string variant, string entryPoint)
    {
        if (code.Length < 20 || code.Length % 4 != 0 || Word(code, 0) != 0x07230203)
            throw new FormatException("The SPIR-V header is invalid.");
        var floatScalars = new HashSet<uint>();
        var supported = new HashSet<uint>();
        var pointers = new Dictionary<uint, uint>();
        var inputs = new Dictionary<uint, uint>();
        var builtIns = new HashSet<uint>();
        var names = new Dictionary<uint, string>();
        var locations = new Dictionary<uint, uint>();
        ReadOnlySpan<byte> interfaces = [];
        for (int offset = 20; offset < code.Length;)
        {
            uint header = Word(code[offset..], 0);
            int size = (int)(header >> 16) * sizeof(uint);
            if (size == 0 || size > code.Length - offset)
                throw new FormatException("An instruction extends outside the SPIR-V module.");
            var instruction = code.Slice(offset, size);
            switch ((ushort)header)
            {
                case OpEntryPoint when Word(instruction, 1) == Vertex:
                    interfaces = instruction[((12 + ReadString(instruction[12..]).Bytes + 3) & ~3)..];
                    break;
                case OpName:
                    names[Word(instruction, 1)] = ReadString(instruction[8..]).Value;
                    break;
                case OpTypeFloat when Word(instruction, 2) == 32:
                    floatScalars.Add(Word(instruction, 1));
                    supported.Add(Word(instruction, 1));
                    break;
                case OpTypeVector when floatScalars.Contains(Word(instruction, 2)) && Word(instruction, 3) is >= 2 and <= 4:
                    supported.Add(Word(instruction, 1));
                    break;
                case OpTypePointer when Word(instruction, 2) == Input:
                    pointers.Add(Word(instruction, 1), Word(instruction, 3));
                    break;
                case OpVariable when Word(instruction, 3) == Input:
                    inputs.Add(Word(instruction, 2), Word(instruction, 1));
                    break;
                case OpDecorate when Word(instruction, 2) == BuiltIn:
                    builtIns.Add(Word(instruction, 1));
                    break;
                case OpDecorate when Word(instruction, 2) == Location:
                    locations.Add(Word(instruction, 1), Word(instruction, 3));
                    break;
            }
            offset += size;
        }

        for (int offset = 0; offset < interfaces.Length; offset += sizeof(uint))
        {
            uint id = Word(interfaces[offset..], 0);
            if (!inputs.TryGetValue(id, out uint pointer) || builtIns.Contains(id) || supported.Contains(pointers[pointer]))
                continue;
            string name = names.TryGetValue(id, out var member) && member.Length != 0 ? member[(member.LastIndexOf('.') + 1)..]
                : locations.TryGetValue(id, out uint location) ? $"location {location}" : $"%{id}";
            throw Unsupported(programId, variant, entryPoint, SlangTarget.Spirv, name);
        }
    }

    internal static void RequireReflectedInputs(string reflection, string programId, string variant, string entryPoint, SlangTarget target)
    {
        using var document = JsonDocument.Parse(reflection);
        var entry = document.RootElement.GetProperty("entryPoints").EnumerateArray()
            .Single(point => point.GetProperty("name").ValueEquals(entryPoint));
        if (entry.TryGetProperty("parameters", out var parameters))
            foreach (var parameter in parameters.EnumerateArray())
                RequireReflectedInput(parameter, 0, programId, variant, entryPoint, target);
    }

    private static void RequireReflectedInput(
        JsonElement input, int parentLocation, string programId, string variant, string entryPoint, SlangTarget target)
    {
        var bindings = input.TryGetProperty("bindings", out var many) ? many.EnumerateArray().ToArray()
            : input.TryGetProperty("binding", out var one) ? [one] : [];
        int? inputLocation = null;
        bool hasOutput = false;
        foreach (var binding in bindings)
        {
            var kind = binding.GetProperty("kind");
            if (kind.ValueEquals("varyingInput"))
                inputLocation = parentLocation + binding.GetProperty("index").GetInt32();
            else if (kind.ValueEquals("varyingOutput"))
                hasOutput = true;
        }
        if (inputLocation is null && hasOutput)
            return;

        var type = input.GetProperty("type");
        if (type.GetProperty("kind").ValueEquals("struct"))
        {
            foreach (var field in type.GetProperty("fields").EnumerateArray())
                RequireReflectedInput(field, inputLocation ?? parentLocation, programId, variant, entryPoint, target);
            return;
        }
        if (inputLocation is null || IsVertexSystemInput(input))
            return;

        if (type.GetProperty("kind").ValueEquals("vector") && type.GetProperty("elementCount").GetInt32() is >= 2 and <= 4)
            type = type.GetProperty("elementType");
        if (!type.GetProperty("kind").ValueEquals("scalar") || !type.GetProperty("scalarType").ValueEquals("float32"))
        {
            string? name = input.TryGetProperty("name", out var named) ? named.GetString() : null;
            throw Unsupported(programId, variant, entryPoint, target, string.IsNullOrEmpty(name) ? $"location {inputLocation}" : name);
        }
    }

    private static bool IsVertexSystemInput(JsonElement input)
    {
        if (!input.TryGetProperty("semanticName", out var semantic) ||
            (input.TryGetProperty("semanticIndex", out var index) && index.GetInt32() != 0))
            return false;
        var name = semantic.GetString().AsSpan().TrimEnd('0');
        return name.Equals("SV_VERTEXID", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("SV_INSTANCEID", StringComparison.OrdinalIgnoreCase);
    }

    private static ShaderBuildException Unsupported(string programId, string variant, string entryPoint, SlangTarget target, string name)
    {
        string targetName = target switch
        {
            SlangTarget.Spirv => "SPIR-V",
            SlangTarget.Hlsl => "HLSL",
            _ => "Metal",
        };
        return new ShaderBuildException(ShaderBuildFailure.VertexInputFormatUnsupported,
            $"Shader program '{programId}' variant '{variant}' entry point '{entryPoint}' input '{name}' in {targetName} must use a 32-bit float scalar or a vector of two to four 32-bit floats.")
        { ProgramId = programId, Variant = variant, EntryPoint = entryPoint, Target = target, Varying = name };
    }

    private static uint Word(ReadOnlySpan<byte> code, int index) => BinaryPrimitives.ReadUInt32LittleEndian(code[(index * sizeof(uint))..]);

    private static (string Value, int Bytes) ReadString(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0)
            throw new FormatException("A SPIR-V name is unterminated.");
        return (Encoding.UTF8.GetString(bytes[..end]), end + 1);
    }
}
