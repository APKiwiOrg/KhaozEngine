using System;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace KhaozEngine.Tests.Gui;

internal static class RecordBits
{
    internal static string Float(float value) => ((uint)BitConverter.SingleToInt32Bits(value)).ToString("x8", CultureInfo.InvariantCulture);

    internal static string Four(Vector4 value) => $"{Float(value.X)},{Float(value.Y)},{Float(value.Z)},{Float(value.W)}";

    internal static bool AreEmpty(ReadOnlySpan<float> values) => MemoryMarshal.Cast<float, uint>(values).IndexOfAnyExcept(0u) < 0;

    internal static void Fields(StringBuilder output, ReadOnlySpan<float> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i != 0) output.Append(',');
            output.Append(Float(values[i]));
        }
    }

    internal static void Units(StringBuilder output, ReadOnlySpan<char> values)
    {
        foreach (char unit in values)
            output.Append(((ushort)unit).ToString("x4", CultureInfo.InvariantCulture));
    }
}
