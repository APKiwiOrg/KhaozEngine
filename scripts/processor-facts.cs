using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KhaozEngine.Tests.Gpu;

internal sealed record ProcessorFacts(string Architecture, string? Brand, int? Family, int? Model, int? Stepping,
    ProcessorFacts.Features? X86Features)
{
    internal sealed record Features(bool AVX2, bool FMA, bool AVX512F, bool AVX512VL, bool AVX512BW, bool AVX512DQ);

    public static void Main() =>
        Console.WriteLine($"Vulkan processor {JsonSerializer.Serialize(Read(), ProcessorFactsJson.Default.ProcessorFacts)}");

    internal static ProcessorFacts Read()
    {
        string architecture = RuntimeInformation.ProcessArchitecture.ToString();
        try
        {
            if (X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 1) return ReadX86(architecture);
            return new(architecture, ReadPlatformBrand(), null, null, null, null);
        }
        catch (Exception)
        {
            return new(architecture, null, null, null, null, null);
        }
    }

    static ProcessorFacts ReadX86(string architecture)
    {
        var version = X86Base.CpuId(1, 0);
        int extended = X86Base.CpuId(0, 0).Eax >= 7 ? X86Base.CpuId(7, 0).Ebx : 0;
        int baseFamily = (version.Eax >> 8) & 15;
        int family = baseFamily == 15 ? baseFamily + ((version.Eax >> 20) & 255) : baseFamily;
        int model = (version.Eax >> 4) & 15;
        if (baseFamily is 6 or 15) model |= (version.Eax >> 12) & 240;

        return new(architecture, ReadX86Brand() ?? ReadPlatformBrand(), family, model, version.Eax & 15,
            new(HasBit(extended, 5), HasBit(version.Ecx, 12), HasBit(extended, 16), HasBit(extended, 31),
                HasBit(extended, 30), HasBit(extended, 17)));
    }

    static bool HasBit(int value, int bit) => (value & (1 << bit)) != 0;

    static string? ReadX86Brand()
    {
        const uint firstBrandLeaf = 0x80000002, lastBrandLeaf = 0x80000004;
        if ((uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax < lastBrandLeaf) return null;
        Span<int> words = stackalloc int[12];
        for (uint leaf = firstBrandLeaf; leaf <= lastBrandLeaf; leaf++)
        {
            int offset = (int)(leaf - firstBrandLeaf) * 4;
            (words[offset], words[offset + 1], words[offset + 2], words[offset + 3]) = X86Base.CpuId(unchecked((int)leaf), 0);
        }
        return DecodeBrand(MemoryMarshal.AsBytes(words));
    }

    static string? ReadPlatformBrand()
    {
        if (OperatingSystem.IsMacOS())
        {
            var buffer = new byte[128];
            nuint size = (nuint)buffer.Length;
            if (SysctlByName("machdep.cpu.brand_string", buffer, ref size, IntPtr.Zero, 0) == 0)
                return DecodeBrand(buffer);
        }
        if (OperatingSystem.IsLinux())
        {
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0 && line[..colon].Trim() is "model name" or "Hardware")
                    return line[(colon + 1)..].Trim();
            }
        }
        return null;
    }

    static string? DecodeBrand(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        string value = Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        return value.Length > 0 ? value : null;
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "sysctlbyname")]
    static extern int SysctlByName(string name, [Out] byte[] value, ref nuint size, IntPtr newValue, nuint newSize);
}

[JsonSerializable(typeof(ProcessorFacts))]
internal sealed partial class ProcessorFactsJson : JsonSerializerContext;
