using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace KhaozEngine.Gpu.Internal
{
    /// <summary>Declares the binary32 IEEE exceptional-value policy on each SPIR-V entry point.</summary>
    internal static class SpirvPreciseMath
    {
        // SPV_KHR_float_controls works with the pinned SPIR-V 1.0 module. No IDs or dataflow change.
        internal static byte[] Declare(byte[] spirv)
        {
            ReadOnlySpan<byte> bytes = spirv;
            SpirvValidation.RequireLength(bytes.Length);
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(bytes);
            const string label = "SPIR-V";
            var instructions = new SpirvLocalSize.Instructions(bytes, label);
            var entries = new List<uint>();
            int capabilityEnd = SpirvValidation.HeaderWords, extensionEnd = capabilityEnd, modeEnd = capabilityEnd;
            bool hasCapability = false, hasExtension = false;
            var declared = new HashSet<uint>();
            int offset = SpirvValidation.HeaderWords;
            while (instructions.MoveNext())
            {
                var instruction = instructions.Current;
                int length = instruction.Length;
                uint opcode = instructions.Opcode;
                int minimumLength = opcode switch
                {
                    10 or 17 => 2,
                    15 => 4,
                    16 when length >= 3 && instruction[2] == 4461u => 4,
                    16 => 3,
                    _ => 1,
                };
                if (length < minimumLength)
                    throw new ShaderValidationException(ShaderValidationRefusal.SpirvInstructionMalformed,
                        $"{label}: incomplete SPIR-V instruction while declaring precise float controls.")
                    {
                        Label = label,
                        WordOffset = offset,
                        WordCount = length,
                        ModuleWordCount = words.Length,
                    };
                if (opcode == 17)
                {
                    capabilityEnd = offset + length;
                    extensionEnd = capabilityEnd;
                    hasCapability |= instruction[1] == 4466u;
                }
                if (opcode == 10)
                {
                    extensionEnd = offset + length;
                    hasExtension |= Encoding.UTF8.GetString(MemoryMarshal.AsBytes(instruction[1..]))
                        .TrimEnd('\0') == "SPV_KHR_float_controls";
                }
                if (opcode is 17 or 10 or 11 or 14 or 15 or 16 or 331) modeEnd = offset + length;
                if (opcode == 15) entries.Add(instruction[2]);
                if (opcode == 16 && length == 4 && instruction[2] == 4461u && instruction[3] == 32u)
                    declared.Add(instruction[1]);
                offset += length;
            }
            var output = new List<uint>(words.ToArray());
            foreach (uint entry in entries)
                if (!declared.Contains(entry)) output.InsertRange(modeEnd, new uint[] { (4u << 16) | 16u, entry, 4461u, 32u });
            if (!hasExtension && words[1] < 0x00010400u)
            {
                byte[] name = Encoding.UTF8.GetBytes("SPV_KHR_float_controls\0");
                Array.Resize(ref name, (name.Length + 3) & ~3);
                var instruction = new List<uint> { ((uint)(1 + name.Length / 4) << 16) | 10u };
                instruction.AddRange(MemoryMarshal.Cast<byte, uint>(name).ToArray());
                output.InsertRange(extensionEnd, instruction);
            }
            if (!hasCapability) output.InsertRange(capabilityEnd, new uint[] { (2u << 16) | 17u, 4466u });
            return MemoryMarshal.AsBytes(output.ToArray().AsSpan()).ToArray();
        }
    }
}
