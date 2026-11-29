using System;

namespace KhaozEngine.Gpu.Internal
{
    /// <summary>Reads a compute module's workgroup size straight out of its SPIR-V, so the engine never asks a
    /// caller to repeat the shader's own <c>layout(local_size_x = ...)</c> in C#.
    ///
    /// This exists because of a silent-failure shape in the layer it was written against, the Veldrid stack the
    /// engine ran on until 18.0.0. Its <c>ComputePipelineDescription</c> carried <c>ThreadGroupSizeX/Y/Z</c> and
    /// validated nothing against the shader, and only ONE backend read them: Metal, where they became the
    /// <c>threadsPerThreadgroup</c> argument of <c>dispatchThreadGroups</c> (MSL does not carry the workgroup
    /// size the way SPIR-V does). Vulkan and Direct3D11 ignored them entirely and took the size from the module.
    /// So a description that disagreed with the shader was invisible on two backends and produced WRONG RESULTS
    /// on the third, with no error anywhere. And <c>Veldrid.SPIRV</c> did not report the size back either: its
    /// <c>ComputeCompilationResult</c> carried only the cross-compiled source and a resource-layout reflection.
    /// The three native backends took the size from this parse from the day each shipped, so the bug class has
    /// no home left, and the parse is what keeps it that way.
    ///
    /// Parsing the one execution mode out of the module is a few lines and removes the whole class of bug, so the
    /// engine's <see cref="IGpuComputeShader"/> exposes the size it read rather than trusting a caller-supplied
    /// copy.</summary>
    internal static class SpirvLocalSize
    {
        const uint Magic = 0x07230203;
        const int HeaderWords = 5;
        const uint OpEntryPoint = 15;
        const uint OpExecutionMode = 16;
        const uint OpDecorate = 71;
        const uint OpExecutionModeId = 331;
        const uint ExecutionModelGLCompute = 5;
        const uint ExecutionModeLocalSize = 17;
        const uint ExecutionModeLocalSizeId = 38;
        const uint DecorationBuiltIn = 11;
        const uint BuiltInWorkgroupSize = 25;
        const uint MainNameWord = 0x6e69616d;

        /// <summary>Reads the first literal <c>LocalSize</c> in a GLSL-derived SPIR-V module.</summary>
        public static (uint X, uint Y, uint Z) Parse(byte[] spirv, string label)
        {
            ArgumentNullException.ThrowIfNull(spirv);
            var instructions = new Instructions(spirv, label);
            bool sawLocalSizeId = false;
            while (instructions.MoveNext())
            {
                var words = instructions.Current;
                if (words.Length < 6)
                    continue;
                if (instructions.Opcode == OpExecutionMode && words[2] == ExecutionModeLocalSize)
                    return (words[3], words[4], words[5]);
                if (instructions.Opcode == OpExecutionModeId && words[2] == ExecutionModeLocalSizeId)
                    sawLocalSizeId = true;
            }

            throw new ShaderValidationException(sawLocalSizeId ? ShaderValidationRefusal.ComputeLocalSizeSpecialized : ShaderValidationRefusal.ComputeLocalSizeMissing, sawLocalSizeId
                ? $"{label}: workgroup size comes from specialization constants (LocalSizeId), which the engine " +
                  "cannot resolve. Declare a literal layout(local_size_x = ...) instead."
                : $"{label}: no layout(local_size_x = ...) workgroup-size declaration found. A compute shader must " +
                  "declare one.")
            {
                Label = label,
                ExecutionMode = sawLocalSizeId ? "LocalSizeId" : null,
            };
        }

        /// <summary>Reads the only literal <c>LocalSize</c> of a bundled module's single compute entry named main.</summary>
        internal static (uint X, uint Y, uint Z) ParseBundle(ReadOnlySpan<byte> spirv, string label)
        {
            var instructions = new Instructions(spirv, label);
            uint entry = 0;
            uint? sizeEntry = null;
            (uint X, uint Y, uint Z) size = default;
            while (instructions.MoveNext())
            {
                var words = instructions.Current;
                switch (instructions.Opcode)
                {
                    case OpEntryPoint:
                        if (entry != 0 || words.Length < 5 || words[1] != ExecutionModelGLCompute || words[2] == 0
                            || words[3] != MainNameWord || words[4] != 0)
                            throw new FormatException("Bundled compute SPIR-V must have a single compute entry named main.");
                        entry = words[2];
                        break;
                    case OpDecorate when words.Length >= 4 && words[2] == DecorationBuiltIn && words[3] == BuiltInWorkgroupSize:
                        throw new FormatException("Bundled compute SPIR-V cannot override LocalSize with the WorkgroupSize built-in.");
                    case OpExecutionMode:
                    case OpExecutionModeId:
                        if (words.Length < 3)
                            throw new FormatException("Bundled compute SPIR-V has an incomplete execution mode.");
                        if (words[2] is not (ExecutionModeLocalSize or ExecutionModeLocalSizeId))
                            break;
                        if (sizeEntry.HasValue || instructions.Opcode != OpExecutionMode || words[2] != ExecutionModeLocalSize
                            || words.Length != 6 || words[3] == 0 || words[4] == 0 || words[5] == 0)
                            throw new FormatException("Bundled compute SPIR-V must have a single positive literal LocalSize.");
                        sizeEntry = words[1];
                        size = (words[3], words[4], words[5]);
                        break;
                }
            }

            if (entry == 0 || sizeEntry != entry)
                throw new FormatException("Bundled compute SPIR-V must declare a literal LocalSize for main.");
            return size;
        }

        internal ref struct Instructions
        {
            readonly uint[] _words;
            readonly string _label;
            int _offset;

            public Instructions(ReadOnlySpan<byte> spirv, string label)
            {
                if (spirv.Length < HeaderWords * 4 || spirv.Length % 4 != 0)
                    throw new ShaderValidationException(ShaderValidationRefusal.SpirvLengthInvalid, $"{label}: not a SPIR-V module (length {spirv.Length}).")
                    {
                        Label = label,
                        ByteLength = spirv.Length,
                        MinimumHeaderBytes = HeaderWords * 4,
                        WordBytes = 4,
                    };

                _words = ToWords(spirv);
                if (_words[0] != Magic)
                    throw new ShaderValidationException(ShaderValidationRefusal.SpirvMagicInvalid,
                        $"{label}: not a SPIR-V module (magic 0x{_words[0]:X8}, expected 0x{Magic:X8}).")
                    {
                        Label = label,
                        ActualMagic = _words[0],
                        ExpectedMagic = Magic,
                    };

                _label = label;
                _offset = HeaderWords;
            }

            public ReadOnlySpan<uint> Current { get; private set; }
            public uint Opcode => Current[0] & 0xFFFFu;

            public bool MoveNext()
            {
                if (_offset == _words.Length)
                    return false;
                int count = (int)(_words[_offset] >> 16);
                if (count == 0 || count > _words.Length - _offset)
                    throw new ShaderValidationException(ShaderValidationRefusal.SpirvInstructionMalformed,
                        $"{_label}: truncated or malformed SPIR-V instruction stream.")
                    {
                        Label = _label,
                        WordOffset = _offset,
                        WordCount = count,
                        ModuleWordCount = _words.Length,
                    };
                Current = _words.AsSpan(_offset, count);
                _offset += count;
                return true;
            }
        }

        static uint[] ToWords(ReadOnlySpan<byte> spirv)
        {
            var words = new uint[spirv.Length / 4];
            // SPIR-V words are little-endian in every module glslang / shaderc emits, and the magic check above
            // rejects a byte-reversed module before this is used.
            for (int w = 0; w < words.Length; w++)
            {
                int b = w * 4;
                words[w] = (uint)(spirv[b] | (spirv[b + 1] << 8) | (spirv[b + 2] << 16) | (spirv[b + 3] << 24));
            }
            return words;
        }
    }
}
