using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Internal
{
    internal readonly record struct SpirvResourceDecoration(uint Id, uint Set, uint Binding);

    /// <summary>Reads descriptor-set and binding decorations from a SPIR-V module.</summary>
    internal static class SpirvResourceDecorations
    {
        const uint Magic = 0x07230203;
        const int HeaderWords = 5;
        const uint OpDecorate = 71;
        const uint DecorationBinding = 33;
        const uint DecorationDescriptorSet = 34;

        /// <summary>Every id in the module carrying both a <c>DescriptorSet</c> and a <c>Binding</c>
        /// decoration, keyed by id.</summary>
        /// <param name="spirv">The module bytes, little-endian words as every glslang emission is.</param>
        /// <param name="label">A name for the module, carried in <see cref="ShaderValidationException.Label"/>.</param>
        /// <exception cref="ShaderValidationException">The bytes are not a SPIR-V module, or the instruction
        /// stream is truncated. Reason distinguishes SpirvLengthInvalid, SpirvMagicInvalid and
        /// SpirvInstructionMalformed, with Label. Length refusals carry ByteLength, MinimumHeaderBytes and
        /// WordBytes, magic refusals carry ActualMagic and ExpectedMagic, and malformed instructions carry
        /// WordOffset, WordCount and ModuleWordCount.</exception>
        internal static IReadOnlyDictionary<uint, SpirvResourceDecoration> Read(byte[] spirv, string label)
        {
            ArgumentNullException.ThrowIfNull(spirv);
            if (spirv.Length < HeaderWords * 4 || spirv.Length % 4 != 0)
                throw new ShaderValidationException(ShaderValidationRefusal.SpirvLengthInvalid, $"{label}: not a SPIR-V module (length {spirv.Length}).")
                {
                    Label = label,
                    ByteLength = spirv.Length,
                    MinimumHeaderBytes = HeaderWords * 4,
                    WordBytes = 4,
                };

            uint[] words = ToWords(spirv);
            if (words[0] != Magic)
                throw new ShaderValidationException(ShaderValidationRefusal.SpirvMagicInvalid,
                    $"{label}: not a SPIR-V module (magic 0x{words[0]:X8}, expected 0x{Magic:X8}).")
                {
                    Label = label,
                    ActualMagic = words[0],
                    ExpectedMagic = Magic,
                };

            var sets = new Dictionary<uint, uint>();
            var bindings = new Dictionary<uint, uint>();

            int i = HeaderWords;
            while (i < words.Length)
            {
                uint opcode = words[i] & 0xFFFFu;
                int wordCount = (int)(words[i] >> 16);
                // A zero word count would not advance, so a malformed module cannot spin here.
                if (wordCount <= 0 || i + wordCount > words.Length)
                    throw new ShaderValidationException(ShaderValidationRefusal.SpirvInstructionMalformed, $"{label}: truncated or malformed SPIR-V instruction stream.")
                    {
                        Label = label,
                        WordOffset = i,
                        WordCount = wordCount,
                        ModuleWordCount = words.Length,
                    };

                // OpDecorate: <target id> <decoration> <literals...>. Both decorations this cares about carry
                // exactly one literal, so a four-word instruction is the shape and anything else is not one.
                if (opcode == OpDecorate && wordCount == 4)
                {
                    uint target = words[i + 1];
                    uint decoration = words[i + 2];
                    if (decoration == DecorationDescriptorSet) sets[target] = words[i + 3];
                    else if (decoration == DecorationBinding) bindings[target] = words[i + 3];
                }

                i += wordCount;
            }

            var result = new Dictionary<uint, SpirvResourceDecoration>();
            foreach ((uint id, uint set) in sets)
                if (bindings.TryGetValue(id, out uint binding))
                    result[id] = new SpirvResourceDecoration(id, set, binding);
            return result;
        }

        static uint[] ToWords(byte[] spirv)
        {
            var words = new uint[spirv.Length / 4];
            for (int w = 0; w < words.Length; w++)
            {
                int b = w * 4;
                words[w] = (uint)(spirv[b] | (spirv[b + 1] << 8) | (spirv[b + 2] << 16) | (spirv[b + 3] << 24));
            }
            return words;
        }
    }
}
