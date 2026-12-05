using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

internal sealed class VertexInputFormats(string programId, string variant, string entryPoint)
{
    private const uint Vertex = 0, Input = 1, BuiltIn = 11, Location = 30;
    private const ushort OpName = 5, OpEntryPoint = 15, OpTypeFloat = 22, OpTypeVector = 23,
        OpTypePointer = 32, OpVariable = 59, OpDecorate = 71;

    internal void RequireSpirv(ReadOnlySpan<byte> code)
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
                    interfaces = instruction[(12 + ReadString(instruction[12..]).Bytes + 3 & ~3)..];
                    break;
                case OpName:
                    names[Word(instruction, 1)] = ReadString(instruction[8..]).Value;
                    break;
                case OpTypeFloat when Word(instruction, 2) == 32:
                    floatScalars.Add(Word(instruction, 1));
                    supported.Add(Word(instruction, 1));
                    break;
                case OpTypeVector when floatScalars.Contains(Word(instruction, 2)) && Word(instruction, 3) is >= 1 and <= 4:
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
            string name = names.TryGetValue(id, out var member) ? member[(member.LastIndexOf('.') + 1)..]
                : locations.TryGetValue(id, out uint location) ? $"location {location}" : $"%{id}";
            throw Unsupported(name, "SPIR-V");
        }
    }

    internal void RequireReflected(string reflection, string source, SlangTarget target)
    {
        using var document = JsonDocument.Parse(reflection);
        var point = document.RootElement.GetProperty("entryPoints").EnumerateArray()
            .Single(entry => entry.GetProperty("name").ValueEquals(entryPoint));
        if (!point.TryGetProperty("parameters", out var parameters))
            return;

        bool needsInterface = false;
        foreach (var parameter in parameters.EnumerateArray())
            needsInterface |= RequireReflectedInput(parameter, target);
        if (!needsInterface)
            return;

        try
        {
            if (TextShaderSignature.FirstUnsupportedVertexInput(entryPoint, source, metal: target == SlangTarget.Metal) is { } input)
                throw Unsupported(input, target.ToString());
        }
        catch (FormatException problem)
        {
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Could not read the emitted {target} signature of vertex entry point '{entryPoint}': {problem.Message}", innerException: problem)
            { EntryPoint = entryPoint };
        }
    }

    private bool RequireReflectedInput(JsonElement input, SlangTarget target)
    {
        var bindings = input.TryGetProperty("bindings", out var many) ? many.EnumerateArray().ToArray()
            : input.TryGetProperty("binding", out var one) ? [one] : [];
        bool hasInputBinding = bindings.Any(binding => binding.GetProperty("kind").ValueEquals("varyingInput"));
        if (!hasInputBinding && bindings.Length != 0)
            return false;

        var type = input.GetProperty("type");
        if (type.GetProperty("kind").ValueEquals("struct"))
        {
            bool needsInterface = false;
            foreach (var field in type.GetProperty("fields").EnumerateArray())
                needsInterface |= RequireReflectedInput(field, target);
            return needsInterface;
        }

        // Slang omits direction for system semantics. Resolve ambiguous non-float parameters from the emitted interface.
        string? semantic = input.TryGetProperty("semanticName", out var reflectedSemantic)
            ? reflectedSemantic.GetString()?.ToUpperInvariant() : null;
        if (!hasInputBinding && semantic is null or "SV_VERTEXID" or "SV_INSTANCEID")
            return false;
        if (type.GetProperty("kind").ValueEquals("vector") && type.GetProperty("elementCount").GetInt32() is >= 1 and <= 4)
            type = type.GetProperty("elementType");
        if (type.GetProperty("kind").ValueEquals("scalar") && type.GetProperty("scalarType").ValueEquals("float32"))
            return false;
        if (hasInputBinding)
            throw Unsupported(input.GetProperty("name").GetString()!, target.ToString());
        return true;
    }

    private ShaderBuildException Unsupported(string name, string target)
        => new(ShaderBuildFailure.VertexInputFormatUnsupported,
            $"Shader program '{programId}' variant '{variant}' entry point '{entryPoint}' input '{name}' in {target} must use a 32-bit float scalar or vector of up to four components.")
        { ProgramId = programId, Variant = variant, EntryPoint = entryPoint, Varying = name };

    private static uint Word(ReadOnlySpan<byte> code, int index) => BinaryPrimitives.ReadUInt32LittleEndian(code[(index * sizeof(uint))..]);

    private static (string Value, int Bytes) ReadString(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0)
            throw new FormatException("A SPIR-V name is unterminated.");
        return (Encoding.UTF8.GetString(bytes[..end]), end + 1);
    }
}
