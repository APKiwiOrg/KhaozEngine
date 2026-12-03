using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace KhaozEngine.ShaderBuild;

internal static class SpirvFragmentSignature
{
    private const ushort OpEntryPoint = 15;
    private const ushort OpVariable = 59;
    private const ushort OpDecorate = 71;
    private const uint Fragment = 4;
    private const uint Input = 1;
    private const uint Output = 3;
    private const uint NoPerspective = 13;
    private const uint Flat = 14;
    private const uint Centroid = 16;
    private const uint Sample = 17;
    private const uint Location = 30;

    internal static FragmentCarrierSignature Read(ReadOnlySpan<byte> code)
    {
        if (code.Length < 20 || code.Length % 4 != 0 || Word(code, 0) != 0x07230203)
            throw new FormatException("The SPIR-V header is invalid.");
        var variables = new Dictionary<uint, uint>();
        var locations = new Dictionary<uint, uint>();
        var interpolation = new Dictionary<uint, FragmentInterpolation>();
        var interfaces = ReadOnlySpan<byte>.Empty;
        bool hasFragment = false;
        for (int offset = 20; offset < code.Length;)
        {
            uint header = Word(code[offset..], 0);
            int size = (int)(header >> 16) * 4;
            if (size == 0 || size > code.Length - offset)
                throw new FormatException("An instruction extends outside the SPIR-V module.");
            var instruction = code.Slice(offset, size);
            switch ((ushort)header)
            {
                case OpEntryPoint when size >= 16 && Word(instruction, 1) == Fragment:
                    int nameEnd = instruction[12..].IndexOf((byte)0);
                    if (nameEnd < 0 || hasFragment)
                        throw new FormatException("Expected one SPIR-V fragment entry point with a terminated name.");
                    interfaces = instruction[((12 + nameEnd + 4) & ~3)..];
                    hasFragment = true;
                    break;
                case OpVariable when size >= 16 && Word(instruction, 3) is Input or Output:
                    variables.Add(Word(instruction, 2), Word(instruction, 3));
                    break;
                case OpDecorate when size >= 12:
                    ReadDecoration(instruction, locations, interpolation);
                    break;
            }
            offset += size;
        }
        if (!hasFragment)
            throw new FormatException("The SPIR-V fragment entry point is missing.");

        // Slang flattens fragment varyings into individual interface variables with Location decorations.
        var signature = new FragmentCarrierSignature();
        for (int index = 0; index < interfaces.Length / 4; index++)
        {
            uint id = Word(interfaces, index);
            if (!locations.TryGetValue(id, out var location))
                continue;
            switch (variables.GetValueOrDefault(id))
            {
                case Output:
                    signature.Colors.Add(location);
                    break;
                case Input:
                    signature.Inputs.Add(location, interpolation.GetValueOrDefault(id));
                    break;
            }
        }
        return signature;
    }

    private static uint Word(ReadOnlySpan<byte> code, int index) => BinaryPrimitives.ReadUInt32LittleEndian(code[(index * 4)..]);

    private static void ReadDecoration(ReadOnlySpan<byte> instruction,
        Dictionary<uint, uint> locations, Dictionary<uint, FragmentInterpolation> interpolation)
    {
        uint id = Word(instruction, 1);
        uint decoration = Word(instruction, 2);
        if (decoration == Location && instruction.Length >= 16)
        {
            locations.Add(id, Word(instruction, 3));
            return;
        }
        var mode = decoration switch
        {
            NoPerspective => FragmentInterpolation.NoPerspective,
            Flat => FragmentInterpolation.Flat,
            Centroid => FragmentInterpolation.Centroid,
            Sample => FragmentInterpolation.Sample,
            _ => FragmentInterpolation.Default,
        };
        if (mode != FragmentInterpolation.Default)
            interpolation[id] = interpolation.GetValueOrDefault(id) | mode;
    }
}
